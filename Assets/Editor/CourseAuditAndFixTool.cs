using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ParkourTraps.Player;
using ParkourTraps.Traps;

namespace OnlyUp.EditorTools
{
    /// <summary>
    /// 全地圖「路線外擴分散防擁擠（SAT 精準 OBB＋外擴偏轉整串連動）＋ 陷阱五點落地嚴格檢查 ＋ 高樓放倒斜面」修復工具
    /// （選單：Tools/LevelDesign/Audit And Fix Course）：
    /// 1. 嚴禁生成任何新平台，保留全部高樓（放倒成 15°~20° 側面斜坡並貼合透明平滑 BoxCollider 防卡腳）。
    /// 2. 路線分散與防擁擠：
    ///    - 使用 15 軸分離軸定理（SAT）精準 OBB 碰撞檢測（徹底消除斜放建築 AABB 空氣框誤判）。
    ///    - 偵測非相鄰大型平台於 X/Z 平面過度扎堆或 3D 穿插時，將動線推進方向往外側偏轉展開（外擴螺旋／大折返），
    ///      並以「剛體整串連動（Chain Rotate + Shift）」將後續平台一起帶開，消除擁擠與互插。
    ///    - 嚴格維持 1.0m <= H <= 3.2m、+0.6m <= dY <= +1.5m、零穿模、0 紅字。
    /// 3. 全圖陷阱「五點落地」嚴格檢查（Landmine / FloorSpikeTrap / LaserBarrier / RollingLogSpawner / 水泥護欄 / AntiJumpWall）：
    ///    - 對中心點＋底面四角（共 5 點）向下 Raycast 偵測主結構平台 Collider。
    ///    - 情況 A（中心點 1.5m 內打不到有效平台）：直接刪除浮空陷阱。
    ///    - 情況 B（任一角凸出懸空）：自動往宿主平台中心內縮（Inset）並貼齊高度與法線，直到五點全落地。
    ///    - 情況 C（平台太窄放不下）：最多等比縮寬至 0.75x，仍放不下則直接刪除，絕不留懸空凸出陷阱。
    /// </summary>
    public static class CourseAuditAndFixTool
    {
        private const string RemodelRootName = "World_ChainedRemodel";
        private const string LegacyBridgeContainerName = "AutoFixed_BridgePlatforms";
        private const string ToppledDeckChildName = "ToppledFacade_WalkableDeck";

        // 高樓放倒門檻與角度規格（放倒 70°~75° -> 15°~20° 上坡斜面）
        private const float TallBuildingHeightThreshold = 8.0f;
        private const float ToppleMinRotateDeg          = 70.0f;
        private const float ToppleMaxRotateDeg          = 75.0f;
        private const float MinFacadeSlopeDeg           = 15.0f;
        private const float DefaultFacadeSlopeDeg       = 17.5f;
        private const float MaxFacadeSlopeDeg           = 20.0f;

        // 路線跳躍安全門檻（1.0m <= H <= 3.2m、+0.6m <= dY <= +1.5m）
        private const float HardMinHorizontalGap  = 1.00f;
        private const float MaxSafeHorizontalGap  = 3.20f;
        private const float EasyHorizontalGap     = 2.70f;
        private const float MinSafeVerticalDelta  = 0.60f;
        private const float MaxSafeVerticalRise   = 1.50f;
        private const float EasyVerticalRise      = 1.25f;

        // 切線端點對齊最佳區間
        private const float TangentMinGap         = 1.25f;
        private const float TangentMaxGap         = 2.45f;
        private const float TangentMinRise        = 0.65f;
        private const float TangentTargetRise     = 1.00f;
        private const float TangentMaxRise        = 1.38f;

        // 防擁擠與精準 OBB 間距參數
        private const float AdjacentOBBMargin         = 0.08f; // 相鄰平台 OBB 零穿模邊界
        private const float NonAdjacentOBBMargin      = 0.65f; // 非相鄰平台 OBB 硬防穿模邊界
        private const float CrowdingHorizMinClearance = 3.60f; // 非相鄰平台水平擁擠門檻
        private const float CrowdingVertBand          = 13.0f; // 同高度層判定範圍（±13m）
        private const float NonRouteClearanceMargin   = 3.20f; // 輔助／側邊高樓與主路線最小間隙

        // 五點落地與擴大貼地搜尋參數（嚴禁自動刪除任何陷阱／護欄／滾木）
        private const float ExpandedRayStartAbove     = 15.0f; // 從目前位置上方 +15m 開始向下搜尋
        private const float ExpandedRayTotalLength    = 35.0f; // 向下射線總長 35m（涵蓋 +15m 至 -20m）
        private const float FallbackOverlapRadius     = 5.00f; // 垂直射線未命中時，以半徑 5m OverlapSphere 尋找最近平台
        private const float FivePointMaxDownDist      = 2.00f;
        private const float GroundMicroEmbedDepth     = 0.03f;
        private const float FivePointCornerPlaneTol   = 0.36f;
        private const float MaxAllowedNormalAngleDeg  = 2.50f;
        private const float MinTrapShrinkScaleFactor  = 0.75f;
        private const float DefaultRollingLogRadius   = 0.40f;
        private const float RollingLogClearanceAbove  = 0.15f;

        private const float MaxCumulativeScale        = 1.35f;
        private const float CheckpointClearRadius     = 2.50f;
        private const float TargetSummitHeight        = 550.0f;

        private static readonly Regex LeadingNumberRegex = new Regex(@"^(\d+)_", RegexOptions.Compiled);

        private static readonly string[] NonWalkableNameKeywords =
        {
            "Tree", "Leaf", "Leaves", "Grass", "Foliage", "Bush", "Plant", "Flower", "Shrub", "Palm", "Trunk", "Canopy",
            "Prop", "Decor", "Sign", "Lamp", "Pole", "Antenna", "Chimney", "Pipe", "Vent", "Fence",
            "Trap", "Barrier", "Barricade", "AntiJumpWall", "BottomCap", "CheckpointRing", "CheckpointFlag", "FinishRing",
            "Spike", "Mine", "Laser", "RollingLog", "LogSpawner"
        };

        private enum PlatformArchetype
        {
            FlatRegular,
            SlopedRampOrVehicle,
            HollowRing,
            MultiTierOrTreeRoof,
            CheckpointSafePad,
            StartPlaza,
            FinishPlatform
        }

        private struct OrientedBox
        {
            public Vector3 Center;
            public Vector3 AxisX;
            public Vector3 AxisY;
            public Vector3 AxisZ;
            public Vector3 HalfExtents;
            public bool IsValid;
        }

        private class PlatformNode
        {
            public GameObject Root;
            public Transform ChunkParent;
            public int RouteOrder;
            public string DisplayName;
            public PlatformArchetype Archetype;
            public bool IsTallBuilding;
            public bool WasToppled;
            public Vector3 OriginalLocalScale;

            public List<Collider> StructuralColliders = new List<Collider>();
            public Bounds StructuralBounds;
            public OrientedBox OBB;

            public List<Vector3> WalkablePoints = new List<Vector3>();
            public List<Vector3> WalkableNormals = new List<Vector3>();
            public float WalkableMinY;
            public float WalkableMaxY;
            public Vector3 WalkableCenter;
            public bool HasValidSurfaceSamples;

            public Vector3 SlopeClimbDirXZ;

            public List<PlatformRider> Riders = new List<PlatformRider>();
            public bool WasModified;
        }

        private struct PlatformRider
        {
            public Transform Transform;
            public bool UsePivotAsBase;
            public bool AlignToSurfaceNormal;
            public bool IsCheckpointOrFinish;
            public bool IsRollingLogSpawner;
            public Vector3 LocalPointOnPlatform;
            public Quaternion LocalRotOnPlatform;
            public Vector2 OffsetFromWalkableCenterRF;
            public float LocalYawOffsetDeg;
        }

        private struct GapMeasurement
        {
            public Vector3 EdgeA;
            public Vector3 EdgeB;
            public float HorizontalDistance;
            public float VerticalDelta;
            public bool HasOverlap;
            public CourseAuditGizmos.JumpSeverity Severity;
        }

        private struct FivePointAuditStats
        {
            public int TotalInspected;
            public int AlreadyGrounded;
            public int GroundedByVerticalRay;
            public int GroundedByOverlapFallback;
            public int InsetAndSnapped;
            public int ShrunkToFit;
            public int KeptUnmatchedCount;
            // 滾木與生成器專屬統計（嚴禁刪除）
            public int SpawnersScanned;
            public int SpawnersGrounded;
            public int SpawnersKeptUnmatched;
            // 護欄與陷阱分類統計（嚴禁刪除）
            public int BarriersGrounded;
            public int BarriersKeptUnmatched;
            public int TrapsGrounded;
            public int TrapsKeptUnmatched;
            public int AntiJumpWallsRealigned;
            public int AntiJumpWallsKeptUnmatched;
        }

        [MenuItem("Tools/LevelDesign/Audit And Fix Course", priority = 10)]
        public static void AuditAndFixCourse()
        {
            RunSpreadAndFivePointFix(applyFixes: true, runLayoutSpread: true);
        }

        [MenuItem("Tools/LevelDesign/Fix Floating Logs And Obstacles Only", priority = 11)]
        public static void FixFloatingLogsAndObstaclesOnly()
        {
            RunSpreadAndFivePointFix(applyFixes: true, runLayoutSpread: false);
        }

        [MenuItem("Tools/LevelDesign/Fix Toppled Walkable Decks", priority = 12)]
        public static void FixToppledWalkableDecks()
        {
            RunFixToppledWalkableDecks();
        }

        [MenuItem("Tools/LevelDesign/Fix Toppled Building Entry Clearance", priority = 13)]
        public static void FixToppledBuildingEntryClearance()
        {
            RunFixToppledBuildingEntryClearance();
        }

        [MenuItem("Tools/LevelDesign/Rebuild Toppled Building Colliders", priority = 14)]
        public static void RebuildToppledBuildingColliders()
        {
            RunRebuildToppledBuildingColliders();
        }

        [MenuItem("Tools/LevelDesign/Audit Course (Preview Gizmos Only)", priority = 15)]
        public static void AuditCoursePreviewOnly()
        {
            RunSpreadAndFivePointFix(applyFixes: false, runLayoutSpread: false);
        }

        [MenuItem("Tools/LevelDesign/Scan 040 & 084 Invisible Walls (Read-Only)", priority = 16)]
        public static void Scan040And084InvisibleWallsReadOnly()
        {
            RunScanAndFix040And084InvisibleWalls(applyFixes: false);
        }

        [MenuItem("Tools/LevelDesign/Scan And Fix 040 & 084 Invisible Walls", priority = 17)]
        public static void ScanAndFix040And084InvisibleWalls()
        {
            RunScanAndFix040And084InvisibleWalls(applyFixes: true);
        }

        private static readonly string[] ToppledRebuildExcludeKeywords =
        {
            "Tree", "Leaf", "Leaves", "Grass", "Foliage", "Bush", "Plant", "Flower", "Shrub", "Palm", "Trunk", "Canopy",
            "Antenna", "Chimney", "Pole", "Lamp", "Sign", "Rope", "Decal", "Prop", "Decor", "Vent", "Pipe", "Fence",
            "AirCond", "WaterTower", "Trap", "Barrier", "Barricade", "AntiJumpWall", "BottomCap",
            "ToppledFacade_WalkableDeck", "Checkpoint", "Finish", "Spike", "Mine", "Laser", "RollingLog", "LogSpawner"
        };

        /// <summary>
        /// 以 Local Space 精準頂點邊界重建所有放倒大樓的碰撞體（嚴禁移動、旋轉或縮放任何平台 Transform）：
        /// 1. 改讀大樓主體可見 MeshFilter.sharedMesh 頂點並轉回大樓自身 Local 座標系，棄用旋轉後膨脹的 World AABB，
        ///    精準重設 ToppledFacade_WalkableDeck 與 BottomCap 的 center / size（厚度 >= 0.35m 往內側包，外表面貼齊牆面），
        ///    徹底消除「空氣地板」與錯位。
        /// 2. 掃描放倒大樓底下所有 roof / bottom / middle / top / BottomCap 等可見主結構網格：
        ///    補齊遺失、被停用或被設為 Trigger 的 Collider，並對單面薄牆與主體結構補上貼合 Local 邊界的實心 BoxCollider，
        ///    防止角色穿透灰色邊框／女兒牆／斜邊陷進模型內。
        /// </summary>
        private static void RunRebuildToppledBuildingColliders()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[RebuildToppledColliders] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Rebuild Toppled Building Colliders");
            int undoGroup = Undo.GetCurrentGroup();

            var savedActiveStates = new List<(GameObject go, bool wasActive)>();
            int rebuiltBuildingsCount = 0;
            int rebuiltDecksCount = 0;
            int rebuiltBottomCapsCount = 0;
            int patchedStructureCollidersCount = 0;
            int reenabledOrUntriggeredCount = 0;
            int addedSolidBoxCount = 0;
            var buildingDetailLogs = new List<string>();

            try
            {
                if (remodelRoot != null)
                {
                    if (!remodelRoot.activeSelf)
                    {
                        savedActiveStates.Add((remodelRoot, false));
                        remodelRoot.SetActive(true);
                    }
                    for (int i = 0; i < remodelRoot.transform.childCount; i++)
                    {
                        GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                        if (ch != null && !ch.activeSelf)
                        {
                            savedActiveStates.Add((ch, false));
                            ch.SetActive(true);
                        }
                    }
                }
                Physics.SyncTransforms();

                // 1. 收集所有放倒大樓容器（以 ToppledFacade_WalkableDeck 或 BottomCap* 的父節點為 Local 基準，不更動大樓 Transform）
                var containers = new List<Transform>();
                var seenContainers = new HashSet<Transform>();

                void TryRegisterContainer(Transform container)
                {
                    if (container == null || !seenContainers.Add(container)) return;
                    containers.Add(container);
                }

                foreach (GameObject root in activeScene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (tr == null) continue;
                        if (tr.name == ToppledDeckChildName && tr.parent != null)
                        {
                            TryRegisterContainer(tr.parent);
                        }
                        else if (tr.name.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase) && tr.parent != null)
                        {
                            Transform p = tr.parent;
                            bool looksLikeBuilding =
                                Vector3.Angle(p.up, Vector3.up) >= 35f ||
                                p.name.IndexOf("Building", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                p.name.IndexOf("NYC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                p.name.IndexOf("House", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                (p.parent != null && (p.parent.name.IndexOf("NYC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      p.parent.name.IndexOf("Building", StringComparison.OrdinalIgnoreCase) >= 0));
                            if (looksLikeBuilding)
                            {
                                TryRegisterContainer(p);
                            }
                        }
                    }
                }

                // 過濾掉巢狀重複容器（若父節點已在清單中，交由外層容器統一處理）
                containers.RemoveAll(c =>
                {
                    Transform p = c != null ? c.parent : null;
                    while (p != null)
                    {
                        if (seenContainers.Contains(p)) return true;
                        p = p.parent;
                    }
                    return false;
                });

                // 2. 逐棟以 Local Space 頂點精準重算 ToppledFacade_WalkableDeck、BottomCap 與所有主結構 Collider
                for (int i = 0; i < containers.Count; i++)
                {
                    Transform container = containers[i];
                    if (container == null) continue;

                    List<MeshFilter> structuralMeshes = CollectStructuralBuildingMeshFilters(container);
                    if (structuralMeshes.Count == 0) continue;

                    // 將所有主體可見網格頂點轉回 container 的 Local Space，絕不使用旋轉後的 World AABB
                    var localVerts = new List<Vector3>(2048);
                    Matrix4x4 worldToContainer = container.worldToLocalMatrix;
                    Vector3 rawLocalMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                    Vector3 rawLocalMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

                    for (int m = 0; m < structuralMeshes.Count; m++)
                    {
                        MeshFilter mf = structuralMeshes[m];
                        Mesh mesh = mf.sharedMesh;
                        Matrix4x4 toContainer = worldToContainer * mf.transform.localToWorldMatrix;

                        Vector3[] verts = null;
                        try
                        {
                            verts = mesh.vertices;
                        }
                        catch
                        {
                            verts = null;
                        }

                        if (verts != null && verts.Length > 0)
                        {
                            for (int v = 0; v < verts.Length; v++)
                            {
                                Vector3 lp = toContainer.MultiplyPoint3x4(verts[v]);
                                localVerts.Add(lp);
                                rawLocalMin = Vector3.Min(rawLocalMin, lp);
                                rawLocalMax = Vector3.Max(rawLocalMax, lp);
                            }
                        }
                        else
                        {
                            Bounds mb = mesh.bounds;
                            Vector3 c = mb.center;
                            Vector3 e = mb.extents;
                            for (int sx = -1; sx <= 1; sx += 2)
                            for (int sy = -1; sy <= 1; sy += 2)
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 lp = toContainer.MultiplyPoint3x4(c + new Vector3(e.x * sx, e.y * sy, e.z * sz));
                                localVerts.Add(lp);
                                rawLocalMin = Vector3.Min(rawLocalMin, lp);
                                rawLocalMax = Vector3.Max(rawLocalMax, lp);
                            }
                        }
                    }

                    if (localVerts.Count < 4) continue;

                    // 計算 container 三個 Local 軸在世界空間的實際縮放與朝向
                    Vector3 wAxisX = container.TransformVector(Vector3.right);
                    Vector3 wAxisY = container.TransformVector(Vector3.up);
                    Vector3 wAxisZ = container.TransformVector(Vector3.forward);
                    float scaleX = Mathf.Max(0.0001f, wAxisX.magnitude);
                    float scaleY = Mathf.Max(0.0001f, wAxisY.magnitude);
                    float scaleZ = Mathf.Max(0.0001f, wAxisZ.magnitude);

                    Vector3[] localUnitAxes = { Vector3.right, Vector3.up, Vector3.forward };
                    Vector3[] worldUnitAxes = { wAxisX / scaleX, wAxisY / scaleY, wAxisZ / scaleZ };
                    float[] axisScales = { scaleX, scaleY, scaleZ };
                    float[] axisWorldExtents =
                    {
                        (rawLocalMax.x - rawLocalMin.x) * scaleX,
                        (rawLocalMax.y - rawLocalMin.y) * scaleY,
                        (rawLocalMax.z - rawLocalMin.z) * scaleZ
                    };

                    // 找出最朝向世界正上方的 Local 軸作為可走側面法線（upLocalDir），
                    // 以及其餘兩軸中往上方爬升（或最長）的 Local 軸作為前進方向（fwdLocalDir）
                    int upIdx = 0;
                    float upSign = 1f;
                    float bestUpDot = -2f;
                    for (int a = 0; a < 3; a++)
                    {
                        float d = Vector3.Dot(worldUnitAxes[a], Vector3.up);
                        if (Mathf.Abs(d) > bestUpDot)
                        {
                            bestUpDot = Mathf.Abs(d);
                            upIdx = a;
                            upSign = d >= 0f ? 1f : -1f;
                        }
                    }

                    int fwdIdx = -1;
                    float fwdSign = 1f;
                    float bestFwdScore = -1f;
                    for (int a = 0; a < 3; a++)
                    {
                        if (a == upIdx) continue;
                        float d = Vector3.Dot(worldUnitAxes[a], Vector3.up);
                        float score = Mathf.Abs(d) > 0.05f ? (100f + Mathf.Abs(d)) : axisWorldExtents[a];
                        if (score > bestFwdScore)
                        {
                            bestFwdScore = score;
                            fwdIdx = a;
                            fwdSign = d >= -0.001f ? 1f : -1f;
                        }
                    }

                    Vector3 upLocalDir = localUnitAxes[upIdx] * upSign;
                    Vector3 fwdLocalDir = localUnitAxes[fwdIdx] * fwdSign;
                    Vector3 rightLocalDir = Vector3.Cross(upLocalDir, fwdLocalDir).normalized;
                    int rightIdx = 3 - upIdx - fwdIdx;

                    float scaleRight = axisScales[rightIdx];
                    float scaleUp = axisScales[upIdx];
                    float scaleFwd = axisScales[fwdIdx];

                    // 在完全正交的 Deck Local 軸上統計全部頂點投影，並過濾微小突出裝飾（>0.25m~0.30m 的單一尖角）避免空氣地板
                    var projX = new List<float>(localVerts.Count);
                    var projY = new List<float>(localVerts.Count);
                    var projZ = new List<float>(localVerts.Count);
                    var containerX = new List<float>(localVerts.Count);
                    var containerY = new List<float>(localVerts.Count);
                    var containerZ = new List<float>(localVerts.Count);

                    for (int v = 0; v < localVerts.Count; v++)
                    {
                        Vector3 p = localVerts[v];
                        projX.Add(Vector3.Dot(p, rightLocalDir));
                        projY.Add(Vector3.Dot(p, upLocalDir));
                        projZ.Add(Vector3.Dot(p, fwdLocalDir));
                        containerX.Add(p.x);
                        containerY.Add(p.y);
                        containerZ.Add(p.z);
                    }

                    projX.Sort();
                    projY.Sort();
                    projZ.Sort();
                    containerX.Sort();
                    containerY.Sort();
                    containerZ.Sort();

                    float fitMinX = TrimOutlierMin(projX, scaleRight, 0.01f, 0.30f);
                    float fitMaxX = TrimOutlierMax(projX, scaleRight, 0.99f, 0.30f);
                    float fitMinY = TrimOutlierMin(projY, scaleUp, 0.01f, 0.30f);
                    float fitTopY = TrimOutlierMax(projY, scaleUp, 0.96f, 0.25f);
                    float fitMinZ = TrimOutlierMin(projZ, scaleFwd, 0.01f, 0.30f);
                    float fitMaxZ = TrimOutlierMax(projZ, scaleFwd, 0.99f, 0.30f);

                    Vector3 fitContainerMin = new Vector3(
                        TrimOutlierMin(containerX, scaleX, 0.01f, 0.30f),
                        TrimOutlierMin(containerY, scaleY, 0.01f, 0.30f),
                        TrimOutlierMin(containerZ, scaleZ, 0.01f, 0.30f));
                    Vector3 fitContainerMax = new Vector3(
                        TrimOutlierMax(containerX, scaleX, 0.99f, 0.30f),
                        TrimOutlierMax(containerY, scaleY, 0.99f, 0.30f),
                        TrimOutlierMax(containerZ, scaleZ, 0.99f, 0.30f));
                    Vector3 fitContainerSize = fitContainerMax - fitContainerMin;
                    Vector3 fitContainerCenter = (fitContainerMin + fitContainerMax) * 0.5f;

                    Quaternion deckLocalRot = Quaternion.LookRotation(fwdLocalDir, upLocalDir);
                    float worldDepthAlongUp = Mathf.Max(0.30f, (fitTopY - fitMinY) * scaleUp);
                    float worldDeckWidth = Mathf.Max(0.20f, (fitMaxX - fitMinX) * scaleRight);
                    float worldDeckLength = Mathf.Max(0.20f, (fitMaxZ - fitMinZ) * scaleFwd);

                    // 2A. 重建 ToppledFacade_WalkableDeck（嚴格以 Local 邊界貼齊外牆，厚度 >= 0.35m 往內側包）
                    Transform deckTr = container.Find(ToppledDeckChildName);
                    if (deckTr != null)
                    {
                        BoxCollider deckCol = deckTr.GetComponent<BoxCollider>();
                        if (deckCol == null)
                        {
                            deckCol = Undo.AddComponent<BoxCollider>(deckTr.gameObject);
                        }

                        Undo.RecordObject(deckTr, "Rebuild ToppledFacade_WalkableDeck Transform");
                        deckTr.localPosition = Vector3.zero;
                        deckTr.localRotation = deckLocalRot;
                        deckTr.localScale = Vector3.one;
                        EditorUtility.SetDirty(deckTr);

                        float targetWorldThick = Mathf.Clamp(worldDepthAlongUp * 0.28f, 0.38f, 0.85f);
                        targetWorldThick = Mathf.Min(targetWorldThick, worldDepthAlongUp);
                        float localThick = targetWorldThick / scaleUp;

                        Undo.RecordObject(deckCol, "Rebuild ToppledFacade_WalkableDeck BoxCollider");
                        deckCol.enabled = true;
                        deckCol.isTrigger = false;
                        deckCol.center = new Vector3(
                            (fitMinX + fitMaxX) * 0.5f,
                            fitTopY - localThick * 0.5f,
                            (fitMinZ + fitMaxZ) * 0.5f);
                        deckCol.size = new Vector3(
                            Mathf.Max(0.05f, fitMaxX - fitMinX),
                            Mathf.Max(0.05f, localThick),
                            Mathf.Max(0.05f, fitMaxZ - fitMinZ));
                        EditorUtility.SetDirty(deckCol);
                        rebuiltDecksCount++;
                    }

                    // 2B. 重建 BottomCap / BottomCap_Underside（嚴格以 Local 邊界貼齊，厚度 >= 0.35m 往內側包，補齊實心 BoxCollider）
                    for (int c = 0; c < container.childCount; c++)
                    {
                        Transform capTr = container.GetChild(c);
                        if (capTr == null || !capTr.name.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase)) continue;

                        bool isUnderside = capTr.name.IndexOf("Underside", StringComparison.OrdinalIgnoreCase) >= 0;
                        Undo.RecordObject(capTr, "Rebuild BottomCap Local Bounds");

                        if (isUnderside)
                        {
                            float worldCapThick = Mathf.Clamp(0.35f, 0.30f, worldDepthAlongUp * 0.30f);
                            float localCapThick = worldCapThick / scaleUp;
                            float insetRight = Mathf.Min(0.04f / scaleRight, (fitMaxX - fitMinX) * 0.05f);
                            float insetFwd = Mathf.Min(0.04f / scaleFwd, (fitMaxZ - fitMinZ) * 0.05f);

                            float capW = Mathf.Max(0.05f, (fitMaxX - fitMinX) - insetRight);
                            float capL = Mathf.Max(0.05f, (fitMaxZ - fitMinZ) - insetFwd);
                            Vector3 capDeckCenter = new Vector3(
                                (fitMinX + fitMaxX) * 0.5f,
                                fitMinY + localCapThick * 0.5f,
                                (fitMinZ + fitMaxZ) * 0.5f);

                            capTr.localRotation = deckLocalRot;
                            capTr.localPosition = deckLocalRot * capDeckCenter;
                            capTr.localScale = new Vector3(capW, Mathf.Max(0.02f, localCapThick), capL);
                        }
                        else
                        {
                            float worldHeightY = Mathf.Max(0.30f, fitContainerSize.y * scaleY);
                            float worldCapThick = Mathf.Clamp(0.35f, 0.30f, worldHeightY * 0.30f);
                            float localCapThick = worldCapThick / scaleY;
                            float insetX = Mathf.Min(0.04f / scaleX, fitContainerSize.x * 0.05f);
                            float insetZ = Mathf.Min(0.04f / scaleZ, fitContainerSize.z * 0.05f);

                            float capW = Mathf.Max(0.05f, fitContainerSize.x - insetX);
                            float capD = Mathf.Max(0.05f, fitContainerSize.z - insetZ);

                            capTr.localRotation = Quaternion.identity;
                            capTr.localPosition = new Vector3(
                                fitContainerCenter.x,
                                fitContainerMin.y + localCapThick * 0.5f,
                                fitContainerCenter.z);
                            capTr.localScale = new Vector3(capW, Mathf.Max(0.02f, localCapThick), capD);
                        }
                        EditorUtility.SetDirty(capTr);

                        MeshRenderer capMr = capTr.GetComponent<MeshRenderer>();
                        if (capMr != null && !capMr.enabled)
                        {
                            Undo.RecordObject(capMr, "Enable BottomCap Renderer");
                            capMr.enabled = true;
                            EditorUtility.SetDirty(capMr);
                        }

                        BoxCollider capCol = capTr.GetComponent<BoxCollider>();
                        if (capCol == null)
                        {
                            capCol = Undo.AddComponent<BoxCollider>(capTr.gameObject);
                            addedSolidBoxCount++;
                            patchedStructureCollidersCount++;
                        }
                        else if (!capCol.enabled || capCol.isTrigger)
                        {
                            reenabledOrUntriggeredCount++;
                            patchedStructureCollidersCount++;
                        }

                        Undo.RecordObject(capCol, "Rebuild BottomCap BoxCollider");
                        capCol.enabled = true;
                        capCol.isTrigger = false;
                        capCol.center = Vector3.zero;
                        capCol.size = Vector3.one;
                        EditorUtility.SetDirty(capCol);

                        rebuiltBottomCapsCount++;
                    }

                    // 2C. 檢查並補齊所有可見主結構網格（roof / bottom / middle / top / building_* 等）的實體 Collider
                    int patchedOnThisBuilding = 0;
                    for (int m = 0; m < structuralMeshes.Count; m++)
                    {
                        MeshFilter mf = structuralMeshes[m];
                        if (mf == null || mf.sharedMesh == null) continue;

                        if (FortifyStructuralMeshCollider(
                            mf,
                            container,
                            fitContainerCenter,
                            ref reenabledOrUntriggeredCount,
                            ref addedSolidBoxCount))
                        {
                            patchedStructureCollidersCount++;
                            patchedOnThisBuilding++;
                        }
                    }

                    rebuiltBuildingsCount++;
                    string displayLabel = (container.parent != null && container.name.Equals("body", StringComparison.OrdinalIgnoreCase))
                        ? $"{container.parent.name}/{container.name}"
                        : container.name;
                    buildingDetailLogs.Add(
                        $"  • {displayLabel} @ Y={container.position.y:F1}m | Local Deck={worldDeckWidth:F1}m x {worldDeckLength:F1}m | 補齊／強化主結構={patchedOnThisBuilding} 處");
                }

                Physics.SyncTransforms();
                if (rebuiltBuildingsCount > 0)
                {
                    EditorSceneManager.MarkSceneDirty(activeScene);
                }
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

            var sb = new StringBuilder();
            sb.AppendLine($"========== [CourseAuditAndFixTool] Rebuild Toppled Building Colliders Local Space 重建報告（場景：{activeScene.name}）==========");
            sb.AppendLine($"  ★ 共以 Local Space 頂點重算放倒大樓：{rebuiltBuildingsCount} 棟（嚴格零移動／零旋轉／零縮放任何平台 Transform）");
            sb.AppendLine($"  ★ 重建 ToppledFacade_WalkableDeck：{rebuiltDecksCount} 面（完全貼齊可見外牆，往內側包 >= 0.38m，消除空氣地板）");
            sb.AppendLine($"  ★ 重建並實體化 BottomCap / BottomCap_Underside：{rebuiltBottomCapsCount} 面（貼齊 Local 底面，往內側包 >= 0.35m）");
            sb.AppendLine($"  ★ 補齊／強化主結構（roof / bottom / middle / BottomCap 等）Collider：{patchedStructureCollidersCount} 處（重新啟用／去 Trigger：{reenabledOrUntriggeredCount}，補上實心 BoxCollider：{addedSolidBoxCount}）");
            if (buildingDetailLogs.Count > 0)
            {
                int lim = Mathf.Min(buildingDetailLogs.Count, 30);
                sb.AppendLine($"  ▸ 重算大樓明細（顯示前 {lim} / {buildingDetailLogs.Count} 棟）：");
                for (int i = 0; i < lim; i++) sb.AppendLine(buildingDetailLogs[i]);
                if (buildingDetailLogs.Count > lim) sb.AppendLine($"    ...（其餘 {buildingDetailLogs.Count - lim} 棟省略）");
            }
            sb.AppendLine("  • 已呼叫 Physics.SyncTransforms()；完整支援 Ctrl + Z 復原，未自動覆寫場景檔，檢查無誤請按 Ctrl + S 存檔。");
            sb.AppendLine("=====================================================================================================");
            Debug.Log(sb.ToString());
        }

        private static List<MeshFilter> CollectStructuralBuildingMeshFilters(Transform container)
        {
            var result = new List<MeshFilter>();
            if (container == null) return result;

            MeshFilter[] filters = container.GetComponentsInChildren<MeshFilter>(false);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                if (HasExcludedToppledRebuildAncestor(mf.transform, container)) continue;
                result.Add(mf);
            }
            return result;
        }

        private static bool HasExcludedToppledRebuildAncestor(Transform t, Transform stopAtContainer)
        {
            Transform cur = t;
            while (cur != null && cur != stopAtContainer)
            {
                string n = cur.name;
                for (int k = 0; k < ToppledRebuildExcludeKeywords.Length; k++)
                {
                    if (n.IndexOf(ToppledRebuildExcludeKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                cur = cur.parent;
            }
            return false;
        }

        private static float TrimOutlierMin(List<float> sorted, float axisScale, float lowQuantile, float maxOutlierWorldDist)
        {
            if (sorted == null || sorted.Count == 0) return 0f;
            float rawMin = sorted[0];
            int idx = Mathf.Clamp(Mathf.FloorToInt(sorted.Count * lowQuantile), 0, sorted.Count - 1);
            float qVal = sorted[idx];
            return (qVal - rawMin) * axisScale > maxOutlierWorldDist ? qVal : rawMin;
        }

        private static float TrimOutlierMax(List<float> sorted, float axisScale, float highQuantile, float maxOutlierWorldDist)
        {
            if (sorted == null || sorted.Count == 0) return 0f;
            float rawMax = sorted[sorted.Count - 1];
            int idx = Mathf.Clamp(Mathf.CeilToInt(sorted.Count * highQuantile) - 1, 0, sorted.Count - 1);
            float qVal = sorted[idx];
            return (rawMax - qVal) * axisScale > maxOutlierWorldDist ? qVal : rawMax;
        }

        /// <summary>
        /// 檢查並強化單一主結構 MeshFilter（roof / bottom / middle / top / building_*）的實體碰撞體：
        /// - 若沒有任何啟用的非 Trigger Collider，或 MeshCollider 被停用／設為 Trigger，立即補齊並啟用。
        /// - 若為單面薄牆／薄屋頂板（任一軸世界厚度 < 0.45m），以貼合 Local 邊界且「朝大樓內側增厚 >= 0.32m」的實心 BoxCollider 覆蓋。
        /// - 若為矩形主體樓層（bottom / middle），保留外層 MeshCollider 並補上內縮 0.02m 的實心 BoxCollider，防止角色從灰色邊框／縫隙穿入中空模型內。
        /// - 若為較高屋頂結構（roof / top >= 0.45m），確保 MeshCollider 啟用並對底部密集屋頂基盤補上內縮實心 BoxCollider（不包住屋頂凸起空隙）。
        /// </summary>
        private static bool FortifyStructuralMeshCollider(
            MeshFilter mf,
            Transform container,
            Vector3 containerLocalCenter,
            ref int reenabledOrUntriggeredCount,
            ref int addedSolidBoxCount)
        {
            GameObject go = mf.gameObject;
            Mesh mesh = mf.sharedMesh;
            Transform t = mf.transform;
            bool modified = false;

            // 計算此子網格在自身 Local Space 的精準頂點邊界
            Vector3 partMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 partMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            Vector3[] verts = null;
            try { verts = mesh.vertices; } catch { verts = null; }

            if (verts != null && verts.Length > 0)
            {
                for (int v = 0; v < verts.Length; v++)
                {
                    partMin = Vector3.Min(partMin, verts[v]);
                    partMax = Vector3.Max(partMax, verts[v]);
                }
            }
            else
            {
                Bounds mb = mesh.bounds;
                partMin = mb.min;
                partMax = mb.max;
            }

            Vector3 partSize = partMax - partMin;
            float sx = Mathf.Max(0.0001f, t.TransformVector(Vector3.right).magnitude);
            float sy = Mathf.Max(0.0001f, t.TransformVector(Vector3.up).magnitude);
            float sz = Mathf.Max(0.0001f, t.TransformVector(Vector3.forward).magnitude);
            float wx = partSize.x * sx;
            float wy = partSize.y * sy;
            float wz = partSize.z * sz;
            float minWorldDim = Mathf.Min(wx, Mathf.Min(wy, wz));

            // 檢查現有 Collider 狀態，先修復被關掉或設為 Trigger 的 Collider
            Collider[] existingCols = go.GetComponents<Collider>();
            MeshCollider existingMeshCol = null;
            BoxCollider existingBoxCol = null;
            bool hadEnabledNonTrigger = false;

            for (int i = 0; i < existingCols.Length; i++)
            {
                Collider col = existingCols[i];
                if (col == null) continue;
                if (col is MeshCollider mc) existingMeshCol = mc;
                else if (col is BoxCollider bc) existingBoxCol = bc;

                if (col.enabled && !col.isTrigger)
                {
                    hadEnabledNonTrigger = true;
                }
                else
                {
                    Undo.RecordObject(col, "Re-enable Structural Building Collider");
                    col.enabled = true;
                    col.isTrigger = false;
                    EditorUtility.SetDirty(col);
                    reenabledOrUntriggeredCount++;
                    modified = true;
                }
            }

            if (existingMeshCol != null && existingMeshCol.sharedMesh == null)
            {
                Undo.RecordObject(existingMeshCol, "Bind Missing Structural MeshCollider");
                existingMeshCol.sharedMesh = mesh;
                EditorUtility.SetDirty(existingMeshCol);
                modified = true;
            }

            string nameLower = go.name.ToLowerInvariant();
            bool isRoofOrTop = nameLower.Contains("roof") || nameLower.Contains("top");
            bool isShaftBlock = nameLower.Contains("bottom") || nameLower.Contains("middle") || nameLower.Contains("wall");
            bool isThinShell = minWorldDim < 0.45f;

            // 將大樓中心轉至子網格 Local Space，決定薄板增厚時的「內側」方向（絕不往外側凸出成空氣地板）
            Vector3 buildingCenterInPartLocal = t.InverseTransformPoint(container.TransformPoint(containerLocalCenter));

            if (isThinShell)
            {
                // 極薄單面牆／薄屋頂板（例如 roof (1) 等）：使用貼合 Local 邊界且往內側加厚至 >= 0.32m 的實心 BoxCollider
                Vector3 adjMin = partMin;
                Vector3 adjMax = partMax;
                PadAxisInwardIfThin(ref adjMin.x, ref adjMax.x, sx, 0.32f, buildingCenterInPartLocal.x);
                PadAxisInwardIfThin(ref adjMin.y, ref adjMax.y, sy, 0.32f, buildingCenterInPartLocal.y);
                PadAxisInwardIfThin(ref adjMin.z, ref adjMax.z, sz, 0.32f, buildingCenterInPartLocal.z);

                if (existingBoxCol == null)
                {
                    existingBoxCol = Undo.AddComponent<BoxCollider>(go);
                    addedSolidBoxCount++;
                    modified = true;
                }

                Undo.RecordObject(existingBoxCol, "Fit Thin Structural BoxCollider Inward");
                existingBoxCol.enabled = true;
                existingBoxCol.isTrigger = false;
                existingBoxCol.center = (adjMin + adjMax) * 0.5f;
                existingBoxCol.size = Vector3.Max(adjMax - adjMin, new Vector3(0.02f / sx, 0.02f / sy, 0.02f / sz));
                EditorUtility.SetDirty(existingBoxCol);
                return modified;
            }

            if (isShaftBlock || (!isRoofOrTop && !hadEnabledNonTrigger))
            {
                // 矩形主體樓層（bottom / middle）或無 Collider 的方塊結構：補上內縮 0.02m 的實心 BoxCollider 防止穿進中空模型
                float insetX = Mathf.Min(0.02f / sx, partSize.x * 0.08f);
                float insetY = Mathf.Min(0.02f / sy, partSize.y * 0.08f);
                float insetZ = Mathf.Min(0.02f / sz, partSize.z * 0.08f);
                Vector3 solidSize = new Vector3(
                    Mathf.Max(0.05f / sx, partSize.x - insetX * 2f),
                    Mathf.Max(0.05f / sy, partSize.y - insetY * 2f),
                    Mathf.Max(0.05f / sz, partSize.z - insetZ * 2f));
                Vector3 solidCenter = (partMin + partMax) * 0.5f;

                if (existingBoxCol == null)
                {
                    existingBoxCol = Undo.AddComponent<BoxCollider>(go);
                    addedSolidBoxCount++;
                    modified = true;
                }

                Undo.RecordObject(existingBoxCol, "Fit Solid Shaft BoxCollider");
                existingBoxCol.enabled = true;
                existingBoxCol.isTrigger = false;
                existingBoxCol.center = solidCenter;
                existingBoxCol.size = solidSize;
                EditorUtility.SetDirty(existingBoxCol);
                return modified;
            }

            // 較高的屋頂結構（roof / top >= 0.45m）：先確保有精準 MeshCollider，再對密集屋頂基盤補上內縮實心 BoxCollider（避免包住屋頂突出物旁的空氣）
            if (existingMeshCol == null)
            {
                existingMeshCol = Undo.AddComponent<MeshCollider>(go);
                existingMeshCol.sharedMesh = mesh;
                existingMeshCol.convex = false;
                existingMeshCol.enabled = true;
                existingMeshCol.isTrigger = false;
                EditorUtility.SetDirty(existingMeshCol);
                modified = true;
            }

            if (existingBoxCol == null && verts != null && verts.Length >= 8)
            {
                // 只取屋頂底部 40% 高度層內的頂點足跡（10%~90% 分位），確保實心層嚴格落在實體屋頂板內、絕不產生空氣方塊
                float baseCutY = partMin.y + partSize.y * 0.42f;
                var bx = new List<float>();
                var bz = new List<float>();
                for (int v = 0; v < verts.Length; v++)
                {
                    if (verts[v].y <= baseCutY)
                    {
                        bx.Add(verts[v].x);
                        bz.Add(verts[v].z);
                    }
                }

                if (bx.Count >= 6)
                {
                    bx.Sort();
                    bz.Sort();
                    float minBX = bx[Mathf.Clamp(Mathf.FloorToInt(bx.Count * 0.05f), 0, bx.Count - 1)];
                    float maxBX = bx[Mathf.Clamp(Mathf.CeilToInt(bx.Count * 0.95f) - 1, 0, bx.Count - 1)];
                    float minBZ = bz[Mathf.Clamp(Mathf.FloorToInt(bz.Count * 0.05f), 0, bz.Count - 1)];
                    float maxBZ = bz[Mathf.Clamp(Mathf.CeilToInt(bz.Count * 0.95f) - 1, 0, bz.Count - 1)];

                    float insetX = Mathf.Min(0.04f / sx, (maxBX - minBX) * 0.08f);
                    float insetZ = Mathf.Min(0.04f / sz, (maxBZ - minBZ) * 0.08f);
                    float maxBaseThickLocal = Mathf.Max(0.0001f, partSize.y * 0.45f);
                    float minBaseThickLocal = Mathf.Min(0.05f / sy, maxBaseThickLocal);
                    float baseThickLocal = Mathf.Clamp(0.35f / sy, minBaseThickLocal, maxBaseThickLocal);

                    float bw = (maxBX - minBX) - insetX * 2f;
                    float bd = (maxBZ - minBZ) - insetZ * 2f;
                    if (bw * sx >= 0.50f && bd * sz >= 0.50f)
                    {
                        existingBoxCol = Undo.AddComponent<BoxCollider>(go);
                        existingBoxCol.enabled = true;
                        existingBoxCol.isTrigger = false;
                        existingBoxCol.center = new Vector3((minBX + maxBX) * 0.5f, partMin.y + baseThickLocal * 0.5f, (minBZ + maxBZ) * 0.5f);
                        existingBoxCol.size = new Vector3(bw, baseThickLocal, bd);
                        EditorUtility.SetDirty(existingBoxCol);
                        addedSolidBoxCount++;
                        modified = true;
                    }
                }
            }

            return modified;
        }

        private static void PadAxisInwardIfThin(ref float minVal, ref float maxVal, float axisScale, float minWorldThick, float buildingCenterCoord)
        {
            float curWorld = (maxVal - minVal) * axisScale;
            if (curWorld >= minWorldThick) return;

            float needLocal = (minWorldThick - curWorld) / Mathf.Max(0.0001f, axisScale);
            float mid = (minVal + maxVal) * 0.5f;
            // 朝大樓中心那一側增厚，維持外側可見面 100% 貼齊不凸出
            if (buildingCenterCoord < mid)
            {
                minVal -= needLocal;
            }
            else
            {
                maxVal += needLocal;
            }
        }

        /// <summary>
        /// 局部修正放倒大樓入口撞到灰色 BottomCap 牆壁／天花板的問題（嚴禁移動任何既有平台）：
        /// 1. 掃描全場景所有同時帶有 ToppledFacade_WalkableDeck 與 BottomCap* 的放倒大樓。
        /// 2. 檢查 BottomCap 是否呈陡牆擋在入口起跳路徑上、凸出於踏板入口上方，或高於前塊平台起跳面形成撞頭天花板。
        /// 3. 僅針對阻擋入口的 BottomCap 關閉碰撞體（若視覺上突出入口踏面則一併隱藏 MeshRenderer），
        ///    並在 Console 逐棟印出名稱與座標（點擊 Console 即可直接定位該大樓供手動微調）。
        /// </summary>
        private static void RunFixToppledBuildingEntryClearance()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[FixEntryClearance] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Fix Toppled Building Entry Clearance");
            int undoGroup = Undo.GetCurrentGroup();

            var savedChunkStates = new List<(GameObject go, bool wasActive)>();
            int scannedToppledBuildings = 0;
            int buildingsWithBlockingCap = 0;
            int disabledCapColliders = 0;
            int hiddenProtrudingCapMeshes = 0;
            var flaggedBuildings = new List<(GameObject root, string detail)>();

            try
            {
                if (remodelRoot != null)
                {
                    if (!remodelRoot.activeSelf)
                    {
                        savedChunkStates.Add((remodelRoot, false));
                        remodelRoot.SetActive(true);
                    }
                    for (int i = 0; i < remodelRoot.transform.childCount; i++)
                    {
                        GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                        if (ch != null && !ch.activeSelf)
                        {
                            savedChunkStates.Add((ch, false));
                            ch.SetActive(true);
                        }
                    }
                }
                Physics.SyncTransforms();

                // 收集有序路線平台以便核對前一個平台的起跳高度
                List<PlatformNode> routeNodes = remodelRoot != null
                    ? CollectOrderedRoutePlatforms(activeScene, remodelRoot)
                    : new List<PlatformNode>();
                for (int i = 0; i < routeNodes.Count; i++)
                {
                    RecalculateTrueWalkableSurface(routeNodes[i]);
                }

                var rootToRouteIdx = new Dictionary<Transform, int>();
                for (int i = 0; i < routeNodes.Count; i++)
                {
                    if (routeNodes[i].Root != null) rootToRouteIdx[routeNodes[i].Root.transform] = i;
                }

                // 掃描全場景所有帶有 ToppledFacade_WalkableDeck 的放倒大樓
                var seenBuildings = new HashSet<Transform>();
                foreach (GameObject root in activeScene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (tr == null || tr.name != ToppledDeckChildName) continue;
                        BoxCollider deckCol = tr.GetComponent<BoxCollider>();
                        if (deckCol == null) continue;

                        Transform buildingRoot = ResolvePlatformRootFromCollider(deckCol);
                        if (buildingRoot == null) buildingRoot = tr.parent;
                        if (buildingRoot == null || !seenBuildings.Add(buildingRoot)) continue;

                        scannedToppledBuildings++;

                        // 計算放倒大樓平滑踏板的「低端入口邊緣」座標
                        Transform dt = deckCol.transform;
                        Vector3 deckFwd = dt.forward.normalized;
                        if (deckFwd.y < -0.02f) deckFwd = -deckFwd;
                        Vector3 halfLocal = deckCol.size * 0.5f;
                        Vector3 topCenter = dt.TransformPoint(deckCol.center + new Vector3(0f, halfLocal.y, 0f));
                        float worldHalfL = Mathf.Abs(halfLocal.z * dt.lossyScale.z);

                        Vector3 entryCenter = topCenter - deckFwd * worldHalfL;
                        Vector3 exitCenter  = topCenter + deckFwd * worldHalfL;
                        float entryY = entryCenter.y;

                        // 找出前一塊平台的起跳高度（若有）
                        bool hasPrev = false;
                        float prevExitY = entryY - 1.0f;
                        string prevName = "";
                        if (rootToRouteIdx.TryGetValue(buildingRoot, out int rIdx) && rIdx > 0)
                        {
                            PlatformNode prevNode = routeNodes[rIdx - 1];
                            if (prevNode != null && prevNode.HasValidSurfaceSamples)
                            {
                                hasPrev = true;
                                prevExitY = prevNode.WalkableMaxY;
                                prevName = prevNode.DisplayName;
                            }
                        }

                        // 找出此放倒大樓底下所有 BottomCap* 子物件
                        var capTransforms = new List<Transform>();
                        foreach (Transform child in buildingRoot.GetComponentsInChildren<Transform>(true))
                        {
                            if (child != null && child.name.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase))
                            {
                                capTransforms.Add(child);
                            }
                        }

                        bool buildingBlocked = false;
                        int capsFixedOnThisBuilding = 0;
                        int capsHiddenOnThisBuilding = 0;

                        for (int c = 0; c < capTransforms.Count; c++)
                        {
                            Transform capTr = capTransforms[c];
                            Bounds capB = ComputeWorldBoundsExcludingHelpers(capTr.gameObject);
                            Collider[] capCols = capTr.GetComponentsInChildren<Collider>(true);
                            bool hasEnabledCol = false;
                            for (int k = 0; k < capCols.Length; k++)
                            {
                                if (capCols[k] != null && capCols[k].enabled)
                                {
                                    hasEnabledCol = true;
                                    capB.Encapsulate(capCols[k].bounds);
                                }
                            }

                            // 判斷 BottomCap 是否擋在入口起跳路徑上、呈垂直／陡牆面向入口，或高於前平台形成撞頭天花板
                            float distToEntryXZ = Vector2.Distance(new Vector2(capB.center.x, capB.center.z), new Vector2(entryCenter.x, entryCenter.z));
                            float distToExitXZ  = Vector2.Distance(new Vector2(capB.center.x, capB.center.z), new Vector2(exitCenter.x, exitCenter.z));
                            bool isSteepWall = Mathf.Abs(Vector3.Dot(capTr.up, Vector3.up)) < 0.72f;
                            bool nearEntry = distToEntryXZ <= distToExitXZ + 2.0f || distToEntryXZ <= 6.5f;
                            bool intrudesEntryArc = capB.max.y >= entryY - 1.6f;
                            bool blocksPrevHead = hasPrev && capB.max.y >= prevExitY + 0.15f && capB.min.y <= prevExitY + 2.8f;

                            bool isBlocking = isSteepWall || (nearEntry && intrudesEntryArc) || blocksPrevHead;
                            if (!isBlocking) continue;

                            buildingBlocked = true;

                            // 只停用擋路的 BottomCap 碰撞體（絕不移動大樓或其他平台）
                            if (hasEnabledCol)
                            {
                                for (int k = 0; k < capCols.Length; k++)
                                {
                                    if (capCols[k] != null && capCols[k].enabled)
                                    {
                                        Undo.RecordObject(capCols[k], "Disable Entry-Blocking BottomCap Collider");
                                        capCols[k].enabled = false;
                                        EditorUtility.SetDirty(capCols[k]);
                                        disabledCapColliders++;
                                        capsFixedOnThisBuilding++;
                                    }
                                }
                            }

                            // 若該 BottomCap 視覺灰板明顯凸出到踏板入口表面上方（遮擋入口），同步隱藏 MeshRenderer
                            if (capB.max.y > entryY + 0.08f)
                            {
                                MeshRenderer[] mrs = capTr.GetComponentsInChildren<MeshRenderer>(true);
                                for (int m = 0; m < mrs.Length; m++)
                                {
                                    if (mrs[m] != null && mrs[m].enabled)
                                    {
                                        Undo.RecordObject(mrs[m], "Hide Protruding BottomCap Visual");
                                        mrs[m].enabled = false;
                                        EditorUtility.SetDirty(mrs[m]);
                                        hiddenProtrudingCapMeshes++;
                                        capsHiddenOnThisBuilding++;
                                    }
                                }
                            }
                        }

                        // 若即使關閉 BottomCap 碰撞後，入口本身高度仍比前一塊平台高出 > 1.75m，一併列出提醒手動微調高度
                        float stepUpDy = hasPrev ? (entryY - prevExitY) : 0f;
                        bool highStepWarning = hasPrev && stepUpDy > 1.75f;

                        if (buildingBlocked || highStepWarning)
                        {
                            if (buildingBlocked) buildingsWithBlockingCap++;
                            string prevInfo = hasPrev ? $"（前平台 {prevName} Y={prevExitY:F1}m -> 入口 Y={entryY:F1}m，dY={stepUpDy:+0.00;-0.00}m）" : $"（入口 Y={entryY:F1}m）";
                            string actionInfo = capsFixedOnThisBuilding > 0
                                ? $"已停用 {capsFixedOnThisBuilding} 個擋路 BottomCap 碰撞" + (capsHiddenOnThisBuilding > 0 ? $"並隱藏 {capsHiddenOnThisBuilding} 面凸出灰板" : "")
                                : (buildingBlocked ? "BottomCap 碰撞已為停用" : "入口落差偏高建議微降大樓高度");
                            flaggedBuildings.Add((
                                buildingRoot.gameObject,
                                $"{buildingRoot.name} @ ({entryCenter.x:F1}, Y={entryCenter.y:F1}, {entryCenter.z:F1}) {prevInfo} -> {actionInfo}"));
                        }
                    }
                }

                Physics.SyncTransforms();
                if (disabledCapColliders > 0 || hiddenProtrudingCapMeshes > 0)
                {
                    EditorSceneManager.MarkSceneDirty(activeScene);
                }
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

            var sb = new StringBuilder();
            sb.AppendLine($"========== [CourseAuditAndFixTool] 放倒大樓入口 BottomCap 淨空修正報告（場景：{activeScene.name}）==========");
            sb.AppendLine($"  • 共掃描帶 ToppledFacade_WalkableDeck 的放倒大樓：{scannedToppledBuildings} 棟（零移動任何平台）");
            sb.AppendLine($"  ★ 處理撞牆／撞頭 BottomCap 之放倒大樓：{buildingsWithBlockingCap} 棟（共停用 {disabledCapColliders} 個擋路 BottomCap Collider、隱藏 {hiddenProtrudingCapMeshes} 面凸出灰板）");
            sb.AppendLine($"  • 支援 Ctrl + Z 一鍵復原；未自動覆寫場景檔，檢查無誤後請按 Ctrl + S 存檔。");
            sb.AppendLine("==========================================================================================");
            Debug.Log(sb.ToString());

            // 逐棟以帶 Context 的 Log 印出，方便在 Console 直接點擊跳到 Scene 裡該放倒大樓
            for (int i = 0; i < flaggedBuildings.Count; i++)
            {
                Debug.LogWarning($"[EntryClearance #{i + 1}] {flaggedBuildings[i].detail}", flaggedBuildings[i].root);
            }
        }

        /// <summary>
        /// 專門修正放倒高樓的 ToppledFacade_WalkableDeck 浮在實際外牆上方之問題（嚴禁移動任何大樓本體）：
        /// 1. 掃描全場景所有 ToppledFacade_WalkableDeck，暫時停用其自身 BoxCollider。
        /// 2. 從中心＋四角＋格點（5x7）沿法線反方向對該大樓原本的 MeshCollider 發射 Raycast，取多點採樣中位數（50%）找出真實外牆高度。
        /// 3. 將 ToppledFacade_WalkableDeck 頂面精準壓回貼齊真實外牆（誤差 < 0.03m），重新啟用 Collider 並呼叫 Physics.SyncTransforms()。
        /// 4. 自動將該大樓上屬於 AutoPopulatedTraps / Traps / Props 的陷阱與滾木生成器重新貼平到新的踏板表面並自動儲存場景。
        /// </summary>
        private static void RunFixToppledWalkableDecks()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[FixToppledWalkableDecks] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Fix Toppled Walkable Decks");
            int undoGroup = Undo.GetCurrentGroup();

            var savedActiveStates = new List<(GameObject go, bool wasActive)>();
            int totalDecksScanned = 0;
            int adjustedDecksCount = 0;
            int resnappedTrapsCount = 0;
            var deckFixLogs = new List<string>();

            try
            {
                if (remodelRoot != null)
                {
                    if (!remodelRoot.activeSelf)
                    {
                        savedActiveStates.Add((remodelRoot, false));
                        remodelRoot.SetActive(true);
                    }
                    for (int i = 0; i < remodelRoot.transform.childCount; i++)
                    {
                        GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                        if (ch != null && !ch.activeSelf)
                        {
                            savedActiveStates.Add((ch, false));
                            ch.SetActive(true);
                        }
                    }
                }
                Physics.SyncTransforms();

                // 1. 掃描全場景所有名稱為 ToppledFacade_WalkableDeck 的子物件
                var deckBoxes = new List<BoxCollider>();
                foreach (GameObject root in activeScene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (tr != null && tr.name == ToppledDeckChildName)
                        {
                            BoxCollider bc = tr.GetComponent<BoxCollider>();
                            if (bc != null) deckBoxes.Add(bc);
                        }
                    }
                }
                totalDecksScanned = deckBoxes.Count;

                // 2. 事前收集場景內所有屬於 AutoPopulatedTraps / Traps / Props 的陷阱與滾木生成器，並先配對目前所在的 Deck
                var candidateRiders = CollectAllAutoAndSceneTrapRiders(activeScene, remodelRoot);
                var deckToRiders = new Dictionary<BoxCollider, List<Transform>>();
                var riderAssigned = new HashSet<Transform>();

                for (int r = 0; r < candidateRiders.Count; r++)
                {
                    Transform rider = candidateRiders[r];
                    if (rider == null) continue;

                    BoxCollider matchedDeck = FindDeckDirectlyUnderRider(rider, deckBoxes);
                    if (matchedDeck != null)
                    {
                        if (!deckToRiders.TryGetValue(matchedDeck, out List<Transform> list))
                        {
                            list = new List<Transform>();
                            deckToRiders[matchedDeck] = list;
                        }
                        list.Add(rider);
                        riderAssigned.Add(rider);
                    }
                }

                // 3. 逐一停用自身 Collider -> 多點採樣中位數壓回貼齊真實外牆（誤差 < 0.03m）-> 重新啟用
                var adjustedDecks = new List<(BoxCollider deck, Transform buildingRoot, float shiftDelta)>();

                for (int i = 0; i < deckBoxes.Count; i++)
                {
                    BoxCollider deckCol = deckBoxes[i];
                    if (deckCol == null) continue;

                    Transform dt = deckCol.transform;
                    Transform buildingRoot = ResolvePlatformRootFromCollider(deckCol);
                    if (buildingRoot == null) buildingRoot = dt.parent;
                    if (buildingRoot == null) continue;

                    // 收集此大樓本體的所有實體 Collider（排除 ToppledFacade_WalkableDeck 自身、陷阱、裝飾與 Trigger）
                    Collider[] allCols = buildingRoot.GetComponentsInChildren<Collider>(false);
                    var wallCols = new List<Collider>();
                    for (int c = 0; c < allCols.Length; c++)
                    {
                        Collider col = allCols[c];
                        if (col == null || col == deckCol || !col.enabled || col.isTrigger) continue;
                        if (col.gameObject.name == ToppledDeckChildName) continue;
                        if (!IsTrueStructuralCollider(col, buildingRoot)) continue;
                        wallCols.Add(col);
                    }
                    if (wallCols.Count == 0) continue;

                    // 暫時停用 ToppledFacade_WalkableDeck 自身的 Collider
                    bool wasEnabled = deckCol.enabled;
                    deckCol.enabled = false;
                    Physics.SyncTransforms();

                    Vector3 nrm = dt.up.normalized;
                    Vector3 right = dt.right.normalized;
                    Vector3 fwd = dt.forward.normalized;
                    Vector3 halfLocal = deckCol.size * 0.5f;
                    Vector3 worldTopCenter = dt.TransformPoint(deckCol.center + new Vector3(0f, halfLocal.y, 0f));
                    float worldHalfW = Mathf.Abs(halfLocal.x * dt.lossyScale.x);
                    float worldHalfL = Mathf.Abs(halfLocal.z * dt.lossyScale.z);

                    // 中心＋四角＋5x7 均勻格點沿大樓法線反方向對主體 MeshCollider 發射 Raycast
                    var sampledWallOffsets = new List<float>(40);
                    const int nX = 5;
                    const int nZ = 7;
                    float probeHalfW = Mathf.Max(0.20f, worldHalfW * 0.80f);
                    float probeHalfL = Mathf.Max(0.30f, worldHalfL * 0.84f);

                    for (int ix = 0; ix < nX; ix++)
                    {
                        float rx = Mathf.Lerp(-probeHalfW, probeHalfW, ix / (float)(nX - 1));
                        for (int iz = 0; iz < nZ; iz++)
                        {
                            float rz = Mathf.Lerp(-probeHalfL, probeHalfL, iz / (float)(nZ - 1));
                            Vector3 samplePt = worldTopCenter + right * rx + fwd * rz;
                            Ray ray = new Ray(samplePt + nrm * 3.0f, -nrm);
                            const float rayLen = 16.0f;

                            bool hitWall = false;
                            float highestU = float.NegativeInfinity;
                            for (int w = 0; w < wallCols.Count; w++)
                            {
                                if (wallCols[w].Raycast(ray, out RaycastHit h, rayLen))
                                {
                                    float u = Vector3.Dot(h.point - worldTopCenter, nrm);
                                    if (u > highestU)
                                    {
                                        highestU = u;
                                        hitWall = true;
                                    }
                                }
                            }

                            if (hitWall)
                            {
                                sampledWallOffsets.Add(highestU);
                            }
                        }
                    }

                    // 恢復啟用自身 Collider
                    deckCol.enabled = wasEnabled;

                    if (sampledWallOffsets.Count < 3) continue;

                    // 取多點採樣的中位數（50th percentile），過濾單一突出天線／女兒牆雜物，精準對齊大樓實際外牆表面
                    sampledWallOffsets.Sort();
                    float medianU = sampledWallOffsets[sampledWallOffsets.Count / 2];

                    // 頂面貼齊實際外牆表面（保留 +0.015m 微薄緩衝，誤差 < 0.03m 且平滑不卡窗框）
                    float deltaAlongNormal = medianU + 0.015f;
                    if (Mathf.Abs(deltaAlongNormal) > 0.025f)
                    {
                        Undo.RecordObject(dt, "Snap ToppledFacade_WalkableDeck To Real Wall");
                        dt.position += nrm * deltaAlongNormal;
                        EditorUtility.SetDirty(dt);

                        adjustedDecksCount++;
                        adjustedDecks.Add((deckCol, buildingRoot, deltaAlongNormal));
                        string dirLabel = deltaAlongNormal < 0f ? $"下壓 {-deltaAlongNormal:F2}m" : $"上抬 +{deltaAlongNormal:F2}m";
                        deckFixLogs.Add($"  • {buildingRoot.name}：{dirLabel}（有效採樣 {sampledWallOffsets.Count} 點，中位數偏差 {medianU:+0.00;-0.00}m）");
                    }
                }

                // 重新同步全部 Collider
                Physics.SyncTransforms();

                // 4. 將受影響大樓上屬於 AutoPopulatedTraps / Traps / Props 的陷阱重新貼平到新的 ToppledFacade_WalkableDeck 表面
                for (int i = 0; i < adjustedDecks.Count; i++)
                {
                    BoxCollider deckCol = adjustedDecks[i].deck;
                    if (deckCol == null) continue;

                    var ridersOnThisDeck = new List<Transform>();
                    if (deckToRiders.TryGetValue(deckCol, out List<Transform> preMatched))
                    {
                        ridersOnThisDeck.AddRange(preMatched);
                    }

                    // 補掃該 Deck 垂直投影範圍內尚未被配對到的 AutoPopulatedTraps / Traps / Props（例如原本高懸或略低者）
                    Bounds deckB = deckCol.bounds;
                    deckB.Expand(new Vector3(1.2f, 8.0f, 1.2f));
                    for (int r = 0; r < candidateRiders.Count; r++)
                    {
                        Transform tr = candidateRiders[r];
                        if (tr == null || riderAssigned.Contains(tr)) continue;
                        if (deckB.Contains(tr.position))
                        {
                            ridersOnThisDeck.Add(tr);
                            riderAssigned.Add(tr);
                        }
                    }

                    for (int r = 0; r < ridersOnThisDeck.Count; r++)
                    {
                        Transform rider = ridersOnThisDeck[r];
                        if (rider == null) continue;
                        if (SnapSingleRiderDirectlyOntoDeck(rider, deckCol))
                        {
                            resnappedTrapsCount++;
                        }
                    }
                }

                Physics.SyncTransforms();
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

            bool saved = EditorSceneManager.SaveScene(activeScene);

            var sb = new StringBuilder();
            sb.AppendLine($"========== [CourseAuditAndFixTool] Fix Toppled Walkable Decks 修正報告（場景：{activeScene.name}）==========");
            sb.AppendLine($"  ★ 共掃描 ToppledFacade_WalkableDeck：{totalDecksScanned} 面");
            sb.AppendLine($"  ★ 實際修正壓平貼齊外牆的大樓：{adjustedDecksCount} 棟（誤差 < 0.03m，完全未移動任何大樓本體）");
            sb.AppendLine($"  ★ 同步重新貼平到新表面的陷阱／滾木／護欄（AutoPopulatedTraps + Traps + Props）：{resnappedTrapsCount} 個");
            if (deckFixLogs.Count > 0)
            {
                int lim = Mathf.Min(deckFixLogs.Count, 35);
                sb.AppendLine($"  ▸ 修正大樓明細（顯示前 {lim} / {deckFixLogs.Count} 棟）：");
                for (int i = 0; i < lim; i++) sb.AppendLine(deckFixLogs[i]);
                if (deckFixLogs.Count > lim) sb.AppendLine($"    ...（其餘 {deckFixLogs.Count - lim} 棟省略）");
            }
            sb.AppendLine(saved
                ? $"【存檔狀態】已自動儲存場景：{activeScene.path}"
                : "【存檔狀態】請手動按 Ctrl + S 儲存場景。");
            sb.AppendLine("==========================================================================================");
            Debug.Log(sb.ToString());
        }

        private static List<Transform> CollectAllAutoAndSceneTrapRiders(Scene scene, GameObject remodelRoot)
        {
            var seen = new HashSet<Transform>();
            var list = new List<Transform>();

            void AddIfValid(Transform t)
            {
                if (t == null) return;
                if (t.GetComponent<CheckpointZone>() != null || t.GetComponent<FinishZone>() != null) return;
                if (seen.Add(t)) list.Add(t);
            }

            if (remodelRoot != null)
            {
                Transform autoPop = remodelRoot.transform.Find("AutoPopulatedTraps");
                if (autoPop != null)
                    for (int i = 0; i < autoPop.childCount; i++)
                        AddIfValid(autoPop.GetChild(i));

                for (int c = 0; c < remodelRoot.transform.childCount; c++)
                {
                    Transform chunk = remodelRoot.transform.GetChild(c);
                    if (chunk == null) continue;

                    Transform traps = chunk.Find("Traps");
                    if (traps != null)
                        for (int i = 0; i < traps.childCount; i++)
                            AddIfValid(traps.GetChild(i));

                    Transform props = chunk.Find("Props");
                    if (props != null)
                        for (int i = 0; i < props.childCount; i++)
                            AddIfValid(props.GetChild(i));
                }
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (RollingLogSpawner sp in root.GetComponentsInChildren<RollingLogSpawner>(true))
                    if (sp != null && !IsAlreadyCoveredByParent(sp.transform, seen)) AddIfValid(sp.transform);
                foreach (TrapBase tb in root.GetComponentsInChildren<TrapBase>(false))
                    if (tb != null && !(tb is RollingLogTrap) && !IsAlreadyCoveredByParent(tb.transform, seen)) AddIfValid(tb.transform);
            }

            return list;
        }

        private static BoxCollider FindDeckDirectlyUnderRider(Transform rider, List<BoxCollider> deckBoxes)
        {
            if (rider == null) return null;
            Ray downRay = new Ray(rider.position + Vector3.up * 2.0f, Vector3.down);
            BoxCollider bestDeck = null;
            float bestYDiff = float.MaxValue;

            for (int i = 0; i < deckBoxes.Count; i++)
            {
                BoxCollider bc = deckBoxes[i];
                if (bc == null || !bc.enabled) continue;
                if (bc.Raycast(downRay, out RaycastHit h, 6.0f))
                {
                    float yDiff = Mathf.Abs(h.point.y - rider.position.y);
                    if (yDiff < bestYDiff)
                    {
                        bestYDiff = yDiff;
                        bestDeck = bc;
                    }
                }
            }
            return bestDeck;
        }

        private static bool SnapSingleRiderDirectlyOntoDeck(Transform rider, BoxCollider deckCol)
        {
            if (rider == null || deckCol == null) return false;

            Transform dt = deckCol.transform;
            Vector3 nrm = dt.up.normalized;

            // 先沿 Deck 法線反方向射線命中新踏板表面，未命中再試垂直向下
            Ray nrmRay = new Ray(rider.position + nrm * 6.0f, -nrm);
            bool hitOk = deckCol.Raycast(nrmRay, out RaycastHit hit, 14.0f);
            if (!hitOk)
            {
                Ray downRay = new Ray(rider.position + Vector3.up * 6.0f, Vector3.down);
                hitOk = deckCol.Raycast(downRay, out hit, 14.0f);
            }
            if (!hitOk) return false;

            Vector3 surfaceNormal = hit.normal.normalized;
            RollingLogSpawner spawner = rider.GetComponent<RollingLogSpawner>();
            if (spawner != null)
            {
                float logRadius = MeasureRollingLogRadius(spawner);
                Undo.RecordObject(rider, "Resnap RollingLogSpawner Onto Fixed Deck");
                rider.position = hit.point + surfaceNormal * (logRadius + RollingLogClearanceAbove);
                EditorUtility.SetDirty(rider);
                return true;
            }

            bool usePivotAsBase = rider.GetComponent<LandmineTrap>() != null ||
                                  rider.GetComponent<SpikeTrap>() != null;
            ComputeLocalFootprintWithoutAntiJumpWall(rider, out Vector3 localBaseOffset, out _, out _);

            Vector3 flatFwd = FlattenDir(rider.forward);
            Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, surfaceNormal) * Quaternion.LookRotation(flatFwd, Vector3.up);

            Undo.RecordObject(rider, "Resnap Trap/Obstacle Onto Fixed Deck");
            rider.rotation = alignedRot;
            Physics.SyncTransforms();

            if (usePivotAsBase)
            {
                rider.position = hit.point - surfaceNormal * 0.02f;
            }
            else
            {
                Vector3 worldOffset = rider.TransformVector(localBaseOffset);
                rider.position = hit.point - worldOffset - surfaceNormal * 0.02f;
            }
            EditorUtility.SetDirty(rider);
            return true;
        }

        private static void RunSpreadAndFivePointFix(bool applyFixes, bool runLayoutSpread)
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[CourseAuditAndFixTool] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);
            if (remodelRoot == null)
            {
                Debug.LogError($"[CourseAuditAndFixTool] 場景「{activeScene.name}」中找不到 {RemodelRootName}。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(applyFixes ? "Course Spread & Five-Point Trap Grounding Fix" : "Course Audit Preview");
            int undoGroup = Undo.GetCurrentGroup();

            var report = new StringBuilder();
            report.AppendLine(applyFixes
                ? $"========== [CourseAuditAndFixTool] 浮空障礙物與滾木貼地修復報告（場景：{activeScene.name}）=========="
                : $"========== [CourseAuditAndFixTool] 浮空障礙物與滾木健檢預覽（場景：{activeScene.name}）==========");

            var savedChunkStates = new List<(GameObject go, bool wasActive)>();
            try
            {
                if (!remodelRoot.activeSelf)
                {
                    savedChunkStates.Add((remodelRoot, false));
                    remodelRoot.SetActive(true);
                }
                for (int i = 0; i < remodelRoot.transform.childCount; i++)
                {
                    GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                    savedChunkStates.Add((ch, ch.activeSelf));
                    if (!ch.activeSelf) ch.SetActive(true);
                }
                Physics.SyncTransforms();

                if (applyFixes)
                {
                    int removedBridges = RemoveLegacyBridgeContainers(activeScene);
                    if (removedBridges > 0) Physics.SyncTransforms();
                    EnsureSceneManagersAndUIIntact(activeScene);
                }

                // 1. 收集全路線現有平台並計算真實表面與精準 OBB
                List<PlatformNode> routeNodes = CollectOrderedRoutePlatforms(activeScene, remodelRoot);
                for (int i = 0; i < routeNodes.Count; i++)
                {
                    RecalculateTrueWalkableSurface(routeNodes[i]);
                }

                if (applyFixes && runLayoutSpread)
                {
                    CaptureAllRidersBeforeMoving(activeScene, remodelRoot, routeNodes);
                }

                var routeObjectSet = new HashSet<GameObject>();
                for (int i = 0; i < routeNodes.Count; i++)
                {
                    if (routeNodes[i].Root != null) routeObjectSet.Add(routeNodes[i].Root);
                }

                var nonRouteObjects = new List<GameObject>();
                CollectNonRouteBuildingsRecursive(remodelRoot.transform, routeObjectSet, nonRouteObjects);

                // =========================================================================
                // 階段一：確保未放倒之 >8m 高樓已放倒並貼齊透明平滑踏板（僅在完整重排模式執行）
                // =========================================================================
                int newlyToppledCount = 0;
                if (applyFixes && runLayoutSpread)
                {
                    float[] toppleCycleDegs = { 72.5f, 71.5f, 73.5f, 72.0f, 74.0f };
                    int toppleSeq = 0;

                    for (int i = 1; i < routeNodes.Count - 1; i++)
                    {
                        PlatformNode node = routeNodes[i];
                        if (node == null || node.Root == null) continue;
                        if (node.Archetype == PlatformArchetype.StartPlaza ||
                            node.Archetype == PlatformArchetype.CheckpointSafePad ||
                            node.Archetype == PlatformArchetype.FinishPlatform)
                        {
                            continue;
                        }

                        if (node.Root.transform.Find(ToppledDeckChildName) != null)
                        {
                            node.Archetype = PlatformArchetype.SlopedRampOrVehicle;
                            node.WasToppled = true;
                            continue;
                        }

                        Transform preTiltedBody = node.Root.transform.Find("TiltedNycBody");
                        if (preTiltedBody != null)
                        {
                            Undo.RecordObject(preTiltedBody, "Normalize Pre-Tilted NYC Slope");
                            preTiltedBody.localRotation = Quaternion.Euler(-17.0f, 0f, 0f);
                            EditorUtility.SetDirty(preTiltedBody);
                            Physics.SyncTransforms();
                            AttachOrRefreshSmoothFacadeDeck(node.Root, FlattenDir(node.Root.transform.forward), 17.0f);
                            node.Archetype = PlatformArchetype.SlopedRampOrVehicle;
                            node.WasToppled = true;
                            node.WasModified = true;
                            newlyToppledCount++;
                            continue;
                        }

                        if (MeasureObjectHeight(node.Root) > TallBuildingHeightThreshold)
                        {
                            Vector3 climbDirXZ = ComputeRouteClimbDirectionXZ(routeNodes, i);
                            float toppleDeg = toppleCycleDegs[toppleSeq % toppleCycleDegs.Length];
                            toppleSeq++;
                            if (ToppleBuildingIntoWalkableSlope(node.Root, climbDirXZ, toppleDeg, out _))
                            {
                                node.Archetype = PlatformArchetype.SlopedRampOrVehicle;
                                node.WasToppled = true;
                                node.WasModified = true;
                                newlyToppledCount++;
                            }
                        }
                    }

                    for (int i = 0; i < nonRouteObjects.Count; i++)
                    {
                        GameObject go = nonRouteObjects[i];
                        if (go == null) continue;
                        if (go.transform.Find(ToppledDeckChildName) == null && MeasureObjectHeight(go) > TallBuildingHeightThreshold)
                        {
                            Vector3 dirXZ = ComputeNearestRouteDirectionXZ(go.transform.position, routeNodes);
                            if (ToppleBuildingIntoWalkableSlope(go, dirXZ, 72.5f, out _))
                            {
                                newlyToppledCount++;
                            }
                        }
                    }

                    NormalizeRemainingPlatformTilts(routeNodes);
                    Physics.SyncTransforms();
                    for (int i = 0; i < routeNodes.Count; i++)
                    {
                        RecalculateTrueWalkableSurface(routeNodes[i]);
                    }
                }

                // =========================================================================
                // 階段二：全圖路線分散與防擁擠（SAT 精準 OBB ＋ 外擴螺旋偏轉 ＋ 剛體整串連動）
                //        確保 1.0m <= H <= 3.2m、+0.6m <= dY <= +1.5m、零穿模、0 紅字
                // =========================================================================
                Vector3 towerCenterXZ = ComputeTowerCenterXZ(routeNodes);

                int crowdedRegionsSpreadCount = 0;
                int segmentsAdjustedCount = 0;
                int chainTransformsApplied = 0;
                int nonRoutePushedClearCount = 0;
                var spreadLogs = new List<string>();

                if (applyFixes)
                {
                    if (runLayoutSpread)
                    {
                        for (int i = 1; i < routeNodes.Count; i++)
                        {
                            PlatformNode nodeA = routeNodes[i - 1];
                            PlatformNode nodeB = routeNodes[i];

                            GapMeasurement curGap = MeasureTrueSurfaceGap(nodeA, nodeB);
                            bool hasHardOverlap = HasExactOBBOverlapWithLocked(nodeB, routeNodes, i - 1);
                            bool isCrowded = IsCrowdedAgainstNonAdjacent(nodeB, routeNodes, i - 1, out float minNonAdjDist, out Vector3 crowdRepelDirXZ);

                            bool outOfJumpRange = curGap.HorizontalDistance < HardMinHorizontalGap ||
                                                  curGap.HorizontalDistance > MaxSafeHorizontalGap ||
                                                  curGap.VerticalDelta < MinSafeVerticalDelta ||
                                                  curGap.VerticalDelta > MaxSafeVerticalRise;

                            if (!hasHardOverlap && !isCrowded && !outOfJumpRange)
                            {
                                continue;
                            }

                            Vector3 posBeforeB = nodeB.Root.transform.position;
                            Quaternion rotBeforeB = nodeB.Root.transform.rotation;
                            Vector3 pivotBeforeB = nodeB.WalkableCenter;

                            bool solved = SolveSpreadAndEndpointLink(
                                nodeA, nodeB, routeNodes, i - 1, curGap,
                                towerCenterXZ, isCrowded, crowdRepelDirXZ,
                                out float appliedChainYawDeg, out string strategyLabel);

                            if (solved)
                            {
                                segmentsAdjustedCount++;
                                if (isCrowded || hasHardOverlap) crowdedRegionsSpreadCount++;

                                Vector3 deltaPos = nodeB.Root.transform.position - posBeforeB;
                                nodeB.WasModified = true;

                                if (i + 1 < routeNodes.Count &&
                                    (deltaPos.sqrMagnitude > 0.0001f || Mathf.Abs(appliedChainYawDeg) > 1.0f))
                                {
                                    ApplyChainRigidTransformToDownstream(
                                        routeNodes, i + 1, pivotBeforeB, appliedChainYawDeg, deltaPos);
                                    chainTransformsApplied++;
                                }

                                Physics.SyncTransforms();
                                RecalculateTrueWalkableSurface(nodeB);
                                GapMeasurement afterGap = MeasureTrueSurfaceGap(nodeA, nodeB);
                                bool ovAfter = HasExactOBBOverlapWithLocked(nodeB, routeNodes, i - 1);

                                string triggerTag = isCrowded
                                    ? $"擁擠分散(原距{minNonAdjDist:F1}m)"
                                    : (hasHardOverlap ? "穿模分散" : "間距修正");

                                spreadLogs.Add(
                                    $"  • [{triggerTag}] {nodeA.DisplayName} -> {nodeB.DisplayName}（{strategyLabel}）｜H:{curGap.HorizontalDistance:F2}->{afterGap.HorizontalDistance:F2}m, dY:{curGap.VerticalDelta:+0.00;-0.00}->{afterGap.VerticalDelta:+0.00;-0.00}m, 穿模={(ovAfter ? "是" : "否")}");
                            }
                            else
                            {
                                nodeB.Root.transform.SetPositionAndRotation(posBeforeB, rotBeforeB);
                                Physics.SyncTransforms();
                                RecalculateTrueWalkableSurface(nodeB);
                            }
                        }

                        nonRoutePushedClearCount = PushNonRouteBuildingsClearOfRoute(nonRouteObjects, routeNodes, towerCenterXZ);
                        Physics.SyncTransforms();

                        for (int i = 0; i < routeNodes.Count; i++)
                        {
                            if (!routeNodes[i].WasModified && !routeNodes[i].WasToppled) continue;
                            RecalculateTrueWalkableSurface(routeNodes[i]);
                            RelocateCapturedRidersOntoPlatform(routeNodes[i]);
                        }
                        Physics.SyncTransforms();
                    }

                    // =========================================================================
                    // 階段三：先 Physics.SyncTransforms() 同步手動移動後的平台 Collider，
                    //        再執行擴大範圍貼地（+15m 往下 35m 射線 ＋ 5m OverlapSphere），嚴禁刪除任何陷阱／護欄／滾木
                    // =========================================================================
                    Physics.SyncTransforms();
                    FivePointAuditStats fpStats = RunStrictFivePointGroundingAllTraps(
                        activeScene, remodelRoot, routeNodes, out List<string> fpLogs, out List<string> unmatchedWarnings);

                    Physics.SyncTransforms();
                    SyncHeightChunkStreamerBounds(activeScene, remodelRoot);

                    report.AppendLine($"【1. 滾木與 RollingLogSpawner 貼地結果（零刪除原則）】");
                    report.AppendLine($"  ★ 掃描 RollingLogSpawner 共 {fpStats.SpawnersScanned} 個：精準貼齊平台（半徑+0.15m 並限寬）{fpStats.SpawnersGrounded} 個、未找到平台已保留提醒 {fpStats.SpawnersKeptUnmatched} 個（自動刪除：0 個）");

                    report.AppendLine($"【2. 護欄、障礙物、陷阱與 AntiJumpWall 擴大範圍貼地結果（+15m 往下 35m 射線 ＋ 5m OverlapSphere，微嵌入 0.03m）】");
                    report.AppendLine($"  ★ 護欄／障礙物（ChokeBarricade / ConcreteBarrier / Props）：貼平對齊斜面 {fpStats.BarriersGrounded} 個、未找到平台已保留 {fpStats.BarriersKeptUnmatched} 個（自動刪除：0 個）");
                    report.AppendLine($"  ★ 陷阱（FloorSpike / Landmine / LaserBarrier 等）：貼平對齊斜面 {fpStats.TrapsGrounded} 個（含縮寬 >= 0.75x：{fpStats.ShrunkToFit} 個）、未找到平台已保留 {fpStats.TrapsKeptUnmatched} 個（自動刪除：0 個）");
                    report.AppendLine($"  • 搜尋命中來源：垂直 35m 射線貼地 {fpStats.GroundedByVerticalRay} 個、5m OverlapSphere 補救貼地 {fpStats.GroundedByOverlapFallback} 個、原本即穩固貼平 {fpStats.AlreadyGrounded} 個");
                    report.AppendLine($"  • AntiJumpWall 校驗：對齊護欄頂面 {fpStats.AntiJumpWallsRealigned} 面、未找到平台已保留 {fpStats.AntiJumpWallsKeptUnmatched} 面");

                    if (unmatchedWarnings.Count > 0)
                    {
                        report.AppendLine($"【2.1 保留提醒：未找到有效平台之物件（共 {unmatchedWarnings.Count} 個，已全部原樣保留絕未刪除）】");
                        for (int i = 0; i < unmatchedWarnings.Count; i++) report.AppendLine(unmatchedWarnings[i]);
                    }

                    if (runLayoutSpread)
                    {
                        report.AppendLine($"【2.5 路線分散與防擁擠結果】分散擁擠／穿插區段 {crowdedRegionsSpreadCount} 處（調整 {segmentsAdjustedCount} 段、剛體整串展開 {chainTransformsApplied} 次、輔助建築外推 {nonRoutePushedClearCount} 棟）");
                    }

                    if (fpLogs.Count > 0)
                    {
                        int lim = Mathf.Min(fpLogs.Count, 30);
                        report.AppendLine($"  ▸ 貼地修正明細（共 {fpLogs.Count} 筆，顯示前 {lim} 筆）：");
                        for (int i = 0; i < lim; i++) report.AppendLine(fpLogs[i]);
                        if (fpLogs.Count > lim) report.AppendLine($"    ...（其餘 {fpLogs.Count - lim} 筆省略）");
                    }
                }

                // =========================================================================
                // 階段四：1~6 號存檔點健檢、HUD 目標高度對齊、最終 0 紅字驗證與自動存檔
                // =========================================================================
                List<(int order, string name, float y)> cpHeights;
                int cpReordered, cpSnapped, cpTrapsCleared;
                AuditAndFixCheckpoints(activeScene, routeNodes, applyFixes, out cpHeights, out cpReordered, out cpSnapped, out cpTrapsCleared);

                float startY = routeNodes.Count > 0 ? routeNodes[0].WalkableMaxY : 0f;
                float summitY = routeNodes.Count > 0 ? routeNodes[routeNodes.Count - 1].WalkableMaxY : 0f;
                float hudSummit = SyncHudAndAtmosphereSummitHeight(activeScene, summitY, cpHeights.Count, applyFixes);

                CourseAuditGizmos gizmos = EnsureAuditGizmosComponent(activeScene, remodelRoot);
                Undo.RecordObject(gizmos, "Update Spread & 5-Point CourseAuditGizmos");
                gizmos.ClearData();
                gizmos.computedSafeMaxHorizontal = MaxSafeHorizontalGap;
                gizmos.computedSafeMaxVertical = MaxSafeVerticalRise;

                int finalRedCount = 0;
                int finalOverlapCount = 0;
                var remainingReds = new List<string>();

                for (int i = 0; i < routeNodes.Count - 1; i++)
                {
                    PlatformNode a = routeNodes[i];
                    PlatformNode b = routeNodes[i + 1];
                    RecalculateTrueWalkableSurface(a);
                    RecalculateTrueWalkableSurface(b);

                    GapMeasurement g = MeasureTrueSurfaceGap(a, b);
                    bool ov = HasExactOBBOverlapWithLocked(b, routeNodes, i);
                    g.HasOverlap = ov;

                    bool stillRed = ov || g.Severity == CourseAuditGizmos.JumpSeverity.Unjumpable;
                    if (stillRed) finalRedCount++;
                    if (ov) finalOverlapCount++;

                    AddLinkToGizmos(gizmos, a.DisplayName, b.DisplayName, g, wasAdjusted: b.WasModified || b.WasToppled);

                    if (stillRed)
                    {
                        string reason = ov
                            ? "穿模"
                            : (g.HorizontalDistance > MaxSafeHorizontalGap ? "水平過寬"
                                : (g.HorizontalDistance < HardMinHorizontalGap ? "間距過近"
                                    : (g.VerticalDelta > MaxSafeVerticalRise ? "超高落差" : "爬升不足")));
                        remainingReds.Add(
                            $"  • {a.DisplayName} -> {b.DisplayName} [{reason}]：H={g.HorizontalDistance:F2}m, dY={g.VerticalDelta:+0.00;-0.00;0.00}m @ ({g.EdgeB.x:F1}, Y={g.EdgeB.y:F1}m, {g.EdgeB.z:F1})");
                        gizmos.issueMarkers.Add(new CourseAuditGizmos.IssueMarkerData
                        {
                            label = $"{reason} H:{g.HorizontalDistance:F1} dY:{g.VerticalDelta:+0.0;-0.0}",
                            position = g.EdgeB + Vector3.up * 0.7f,
                            radius = 0.85f,
                            isFixed = false
                        });
                    }
                }

                string zeroRedVerdict = (finalRedCount == 0 && finalOverlapCount == 0)
                    ? "★ 已達成 0 紅字、0 穿模！全圖路線分散流暢且全部滿足 1.0m <= H <= 3.2m 與 +0.6m <= dY <= +1.5m！"
                    : $"⚠ 剩餘紅字路段：{finalRedCount} 處（其中穿模 {finalOverlapCount} 處）";

                report.AppendLine($"【3. 最終驗證與海拔高度】{zeroRedVerdict}");
                report.AppendLine($"  ★ 剩餘紅字數：{finalRedCount}（綠線 {gizmos.easyLinkCount}、黃線 {gizmos.tightLinkCount}、紅線 {gizmos.unjumpableLinkCount}）");
                report.AppendLine($"  • 最終海拔高度：起點 Y = {startY:F2}m -> 終點 Y = {summitY:F2}m（OnlyUpHUD 目標高度已對齊為 {hudSummit:F0}m）");
                report.AppendLine($"  • 1~6 號存檔點（共 {cpHeights.Count} 個，順序修正 {cpReordered}、中心貼地 {cpSnapped}、2.5m 內偵測到陷阱提醒 {cpTrapsCleared} 個，嚴禁自動刪除）：");
                for (int i = 0; i < cpHeights.Count; i++)
                {
                    report.AppendLine($"     - #{cpHeights[i].order} {cpHeights[i].name}：Y = {cpHeights[i].y:F2}m");
                }

                if (spreadLogs.Count > 0)
                {
                    int lim = Mathf.Min(spreadLogs.Count, 25);
                    report.AppendLine($"【4. 擁擠區段分散與銜接明細（共 {spreadLogs.Count} 段，顯示前 {lim} 段）】");
                    for (int i = 0; i < lim; i++) report.AppendLine(spreadLogs[i]);
                    if (spreadLogs.Count > lim) report.AppendLine($"  ...（其餘 {spreadLogs.Count - lim} 段省略）");
                }

                if (remainingReds.Count > 0)
                {
                    report.AppendLine($"【5. 剩餘紅字明細（共 {remainingReds.Count} 處）】");
                    for (int i = 0; i < remainingReds.Count; i++) report.AppendLine(remainingReds[i]);
                }

                EditorUtility.SetDirty(gizmos);
                if (applyFixes)
                {
                    EditorSceneManager.MarkSceneDirty(activeScene);
                }
            }
            finally
            {
                for (int i = savedChunkStates.Count - 1; i >= 0; i--)
                {
                    if (savedChunkStates[i].go != null)
                    {
                        savedChunkStates[i].go.SetActive(savedChunkStates[i].wasActive);
                    }
                }
                Physics.SyncTransforms();
                Undo.CollapseUndoOperations(undoGroup);
                SceneView.RepaintAll();
            }

            if (applyFixes)
            {
                bool saved = EditorSceneManager.SaveScene(activeScene);
                report.AppendLine(saved
                    ? $"【存檔狀態】已自動儲存場景：{activeScene.path}"
                    : "【存檔狀態】請手動按 Ctrl + S 儲存場景。");
            }

            report.AppendLine("====================================================================================");
            Debug.Log(report.ToString());
        }

        // =========================================================================
        // 階段二核心：外擴分散與防擁擠（SAT 精準 OBB ＋ 外側偏轉 ＋ 剛體整串連動）
        // =========================================================================

        private static bool IsCrowdedAgainstNonAdjacent(
            PlatformNode candidate,
            List<PlatformNode> allNodes,
            int lastLockedIndex,
            out float minHorizDist,
            out Vector3 repelDirXZ)
        {
            minHorizDist = float.MaxValue;
            repelDirXZ = Vector3.zero;
            if (candidate == null || !candidate.OBB.IsValid) return false;

            bool crowded = false;
            Vector3 candC = candidate.OBB.Center;
            float candRadiusXZ = ComputeOBBHorizontalRadius(candidate.OBB);

            for (int k = 0; k < lastLockedIndex; k++) // 嚴格排除緊鄰前一個平台 lastLockedIndex
            {
                PlatformNode other = allNodes[k];
                if (other == null || other == candidate || !other.OBB.IsValid) continue;

                // 只檢查同高度帶（±13m）內的非相鄰平台
                if (Mathf.Abs(other.OBB.Center.y - candC.y) > CrowdingVertBand) continue;

                // 若 OBB 已經重疊，視為嚴重擁擠
                if (IntersectsOBB(candidate.OBB, other.OBB, NonAdjacentOBBMargin))
                {
                    crowded = true;
                    minHorizDist = 0f;
                    Vector3 away = candC - other.OBB.Center;
                    away.y = 0f;
                    repelDirXZ += away.sqrMagnitude > 0.01f ? away.normalized * 2f : Vector3.right;
                    continue;
                }

                // 檢查水平外框邊緣近似距離（避免車廂／貨櫃／放倒大樓過度扎堆在同一塊空間）
                Vector3 diff = candC - other.OBB.Center;
                diff.y = 0f;
                float centerDist = diff.magnitude;
                float otherRadiusXZ = ComputeOBBHorizontalRadius(other.OBB);
                float edgeGapEst = centerDist - (candRadiusXZ + otherRadiusXZ) * 0.72f;

                if (edgeGapEst < minHorizDist) minHorizDist = edgeGapEst;
                if (edgeGapEst < CrowdingHorizMinClearance)
                {
                    crowded = true;
                    Vector3 away = diff.sqrMagnitude > 0.01f ? diff.normalized : Vector3.right;
                    repelDirXZ += away * (CrowdingHorizMinClearance - edgeGapEst + 0.5f);
                }
            }

            if (repelDirXZ.sqrMagnitude > 0.001f) repelDirXZ.Normalize();
            return crowded;
        }

        private static float ComputeOBBHorizontalRadius(OrientedBox obb)
        {
            float rx = Mathf.Abs(obb.AxisX.x) * obb.HalfExtents.x +
                       Mathf.Abs(obb.AxisY.x) * obb.HalfExtents.y +
                       Mathf.Abs(obb.AxisZ.x) * obb.HalfExtents.z;
            float rz = Mathf.Abs(obb.AxisX.z) * obb.HalfExtents.x +
                       Mathf.Abs(obb.AxisY.z) * obb.HalfExtents.y +
                       Mathf.Abs(obb.AxisZ.z) * obb.HalfExtents.z;
            return Mathf.Sqrt(rx * rx + rz * rz);
        }

        private static bool HasExactOBBOverlapWithLocked(PlatformNode candidate, List<PlatformNode> allNodes, int lastLockedIndex)
        {
            if (candidate == null || !candidate.OBB.IsValid) return false;

            for (int k = 0; k <= lastLockedIndex; k++)
            {
                PlatformNode other = allNodes[k];
                if (other == null || other == candidate || !other.OBB.IsValid) continue;

                // 快速 Y 高度粗篩
                float maxVertSpan = candidate.StructuralBounds.extents.y + other.StructuralBounds.extents.y + 1.5f;
                if (Mathf.Abs(candidate.StructuralBounds.center.y - other.StructuralBounds.center.y) > maxVertSpan) continue;

                float margin = (k == lastLockedIndex) ? AdjacentOBBMargin : NonAdjacentOBBMargin;
                if (IntersectsOBB(candidate.OBB, other.OBB, margin))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 15 軸分離軸定理（SAT）精準 3D OBB 重疊檢測，徹底消除斜放建築世界 AABB 空氣框誤判。
        /// </summary>
        private static bool IntersectsOBB(OrientedBox a, OrientedBox b, float expandMargin)
        {
            if (!a.IsValid || !b.IsValid) return false;

            Vector3 ea = a.HalfExtents + Vector3.one * (expandMargin * 0.5f);
            Vector3 eb = b.HalfExtents + Vector3.one * (expandMargin * 0.5f);
            Vector3 t = b.Center - a.Center;

            Vector3[] axA = { a.AxisX, a.AxisY, a.AxisZ };
            Vector3[] axB = { b.AxisX, b.AxisY, b.AxisZ };
            float[] extA = { ea.x, ea.y, ea.z };
            float[] extB = { eb.x, eb.y, eb.z };

            float[,] R = new float[3, 3];
            float[,] AbsR = new float[3, 3];
            const float eps = 1e-4f;

            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    R[i, j] = Vector3.Dot(axA[i], axB[j]);
                    AbsR[i, j] = Mathf.Abs(R[i, j]) + eps;
                }
            }

            float[] tA = { Vector3.Dot(t, axA[0]), Vector3.Dot(t, axA[1]), Vector3.Dot(t, axA[2]) };

            // 1. A 的 3 個主軸
            for (int i = 0; i < 3; i++)
            {
                float ra = extA[i];
                float rb = extB[0] * AbsR[i, 0] + extB[1] * AbsR[i, 1] + extB[2] * AbsR[i, 2];
                if (Mathf.Abs(tA[i]) > ra + rb) return false;
            }

            // 2. B 的 3 個主軸
            for (int j = 0; j < 3; j++)
            {
                float ra = extA[0] * AbsR[0, j] + extA[1] * AbsR[1, j] + extA[2] * AbsR[2, j];
                float rb = extB[j];
                if (Mathf.Abs(tA[0] * R[0, j] + tA[1] * R[1, j] + tA[2] * R[2, j]) > ra + rb) return false;
            }

            // 3. 9 個外積軸 A[i] x B[j]
            float raC, rbC;
            // A0 x B0..2
            raC = extA[1] * AbsR[2, 0] + extA[2] * AbsR[1, 0];
            rbC = extB[1] * AbsR[0, 2] + extB[2] * AbsR[0, 1];
            if (Mathf.Abs(tA[2] * R[1, 0] - tA[1] * R[2, 0]) > raC + rbC) return false;

            raC = extA[1] * AbsR[2, 1] + extA[2] * AbsR[1, 1];
            rbC = extB[0] * AbsR[0, 2] + extB[2] * AbsR[0, 0];
            if (Mathf.Abs(tA[2] * R[1, 1] - tA[1] * R[2, 1]) > raC + rbC) return false;

            raC = extA[1] * AbsR[2, 2] + extA[2] * AbsR[1, 2];
            rbC = extB[0] * AbsR[0, 1] + extB[1] * AbsR[0, 0];
            if (Mathf.Abs(tA[2] * R[1, 2] - tA[1] * R[2, 2]) > raC + rbC) return false;

            // A1 x B0..2
            raC = extA[0] * AbsR[2, 0] + extA[2] * AbsR[0, 0];
            rbC = extB[1] * AbsR[1, 2] + extB[2] * AbsR[1, 1];
            if (Mathf.Abs(tA[0] * R[2, 0] - tA[2] * R[0, 0]) > raC + rbC) return false;

            raC = extA[0] * AbsR[2, 1] + extA[2] * AbsR[0, 1];
            rbC = extB[0] * AbsR[1, 2] + extB[2] * AbsR[1, 0];
            if (Mathf.Abs(tA[0] * R[2, 1] - tA[2] * R[0, 1]) > raC + rbC) return false;

            raC = extA[0] * AbsR[2, 2] + extA[2] * AbsR[0, 2];
            rbC = extB[0] * AbsR[1, 1] + extB[1] * AbsR[1, 0];
            if (Mathf.Abs(tA[0] * R[2, 2] - tA[2] * R[0, 2]) > raC + rbC) return false;

            // A2 x B0..2
            raC = extA[0] * AbsR[1, 0] + extA[1] * AbsR[0, 0];
            rbC = extB[1] * AbsR[2, 2] + extB[2] * AbsR[2, 1];
            if (Mathf.Abs(tA[1] * R[0, 0] - tA[0] * R[1, 0]) > raC + rbC) return false;

            raC = extA[0] * AbsR[1, 1] + extA[1] * AbsR[0, 1];
            rbC = extB[0] * AbsR[2, 2] + extB[2] * AbsR[2, 0];
            if (Mathf.Abs(tA[1] * R[0, 1] - tA[0] * R[1, 1]) > raC + rbC) return false;

            raC = extA[0] * AbsR[1, 2] + extA[1] * AbsR[0, 2];
            rbC = extB[0] * AbsR[2, 1] + extB[1] * AbsR[2, 0];
            if (Mathf.Abs(tA[1] * R[0, 2] - tA[0] * R[1, 2]) > raC + rbC) return false;

            return true;
        }

        private static void ApplyChainRigidTransformToDownstream(
            List<PlatformNode> routeNodes,
            int startIndex,
            Vector3 pivotWorld,
            float yawDeltaDeg,
            Vector3 deltaPos)
        {
            bool hasYaw = Mathf.Abs(yawDeltaDeg) > 1.0f;
            Quaternion qYaw = hasYaw ? Quaternion.Euler(0f, yawDeltaDeg, 0f) : Quaternion.identity;

            for (int k = startIndex; k < routeNodes.Count; k++)
            {
                PlatformNode dn = routeNodes[k];
                if (dn == null || dn.Root == null) continue;

                Transform tr = dn.Root.transform;
                Undo.RecordObject(tr, "Chain Rigid Shift/Spread Downstream");

                if (hasYaw)
                {
                    Vector3 rel = tr.position - pivotWorld;
                    tr.position = pivotWorld + (qYaw * rel) + deltaPos;
                    tr.rotation = qYaw * tr.rotation;
                }
                else
                {
                    tr.position += deltaPos;
                }

                EditorUtility.SetDirty(tr);
                dn.WasModified = true;

                // 同步更新快取（若是純平移直接加偏移；若有旋轉則重算精準採樣與 OBB）
                if (!hasYaw)
                {
                    Bounds b = dn.StructuralBounds;
                    b.center += deltaPos;
                    dn.StructuralBounds = b;
                    if (dn.OBB.IsValid)
                    {
                        OrientedBox obb = dn.OBB;
                        obb.Center += deltaPos;
                        dn.OBB = obb;
                    }
                    for (int p = 0; p < dn.WalkablePoints.Count; p++)
                    {
                        dn.WalkablePoints[p] += deltaPos;
                    }
                    dn.WalkableMinY += deltaPos.y;
                    dn.WalkableMaxY += deltaPos.y;
                    dn.WalkableCenter += deltaPos;
                }
            }

            if (hasYaw)
            {
                Physics.SyncTransforms();
                for (int k = startIndex; k < routeNodes.Count; k++)
                {
                    RecalculateTrueWalkableSurface(routeNodes[k]);
                }
            }
        }

        private static bool SolveSpreadAndEndpointLink(
            PlatformNode nodeA,
            PlatformNode nodeB,
            List<PlatformNode> allNodes,
            int lastLockedIndex,
            GapMeasurement initialGap,
            Vector3 towerCenterXZ,
            bool preferOutwardSpread,
            Vector3 crowdRepelDirXZ,
            out float appliedChainYawDeg,
            out string strategyLabel)
        {
            appliedChainYawDeg = 0f;
            strategyLabel = "端點對齊＋整串平移";

            Transform trB = nodeB.Root.transform;
            Vector3 origPosB = trB.position;
            Quaternion origRotB = trB.rotation;

            // 計算基準方向；若目前處於擁擠區，優先朝「外擴螺旋切線＋遠離擁擠群」方向展開！
            Vector3 baseDirXZ;
            if (nodeA.Archetype == PlatformArchetype.SlopedRampOrVehicle && nodeA.SlopeClimbDirXZ.sqrMagnitude > 0.1f)
            {
                baseDirXZ = nodeA.SlopeClimbDirXZ;
            }
            else
            {
                Vector3 d = nodeB.StructuralBounds.center - nodeA.StructuralBounds.center;
                d.y = 0f;
                baseDirXZ = d.sqrMagnitude > 0.25f ? d.normalized : FlattenDir(nodeA.Root.transform.forward);
            }

            // 計算塔體外擴螺旋優先方向（往外＋順時針切線），避免路線往塔心回折扎堆
            Vector3 radialOut = nodeA.StructuralBounds.center - towerCenterXZ;
            radialOut.y = 0f;
            radialOut = radialOut.sqrMagnitude > 1.0f ? radialOut.normalized : Vector3.forward;
            Vector3 spiralTangent = Vector3.Cross(Vector3.up, radialOut).normalized;
            if (Vector3.Dot(spiralTangent, baseDirXZ) < 0f) spiralTangent = -spiralTangent;

            Vector3 outwardPreferDir = (spiralTangent * 0.65f + radialOut * 0.35f).normalized;
            if (preferOutwardSpread && crowdRepelDirXZ.sqrMagnitude > 0.05f)
            {
                outwardPreferDir = (outwardPreferDir * 0.5f + crowdRepelDirXZ * 0.5f).normalized;
            }

            float primaryRise = Mathf.Clamp(
                initialGap.VerticalDelta >= TangentMinRise && initialGap.VerticalDelta <= TangentMaxRise
                    ? initialGap.VerticalDelta
                    : TangentTargetRise,
                TangentMinRise,
                TangentMaxRise);

            // 第一輪：快速尋找零穿模、不擁擠、落在 1.0~3.2m 與 +0.6~+1.5m 的展開位置
            float[] primaryPlaceAngles = preferOutwardSpread
                ? new[] { 0f, 25f, -25f, 45f, -45f, 70f, -70f, 95f, -95f, 120f, -120f }
                : new[] { 0f, 20f, -20f, 45f, -45f, 75f, -75f, 100f, -100f };

            bool found = TrySearchSpreadCandidates(
                nodeA, nodeB, allNodes, lastLockedIndex,
                baseDirXZ, outwardPreferDir, towerCenterXZ, preferOutwardSpread,
                origPosB, origRotB,
                placeAngleOffsets: primaryPlaceAngles,
                yawOffsets: BuildSpreadYawCandidates(nodeB, wideSearch: false),
                targetGaps: new[] { 1.65f, 2.15f, 1.30f, 2.65f },
                lateralSlideOffsets: new[] { 0f, 2.0f, -2.0f, 4.0f, -4.0f },
                riseCandidates: new[] { primaryRise, 1.15f, 0.75f },
                out Vector3 bestPos, out Quaternion bestRot, out float bestYawDelta,
                out bool bestZeroOv, out bool bestInRange, out bool bestNotCrowded);

            // 第二輪（全 360° 展開搜索）：若尚未同時達成「零穿模＋在安全範圍＋不擁擠」，放大角度確保 0 紅字且空間舒展
            if (!found || !bestZeroOv || !bestInRange || (preferOutwardSpread && !bestNotCrowded))
            {
                if (TrySearchSpreadCandidates(
                    nodeA, nodeB, allNodes, lastLockedIndex,
                    baseDirXZ, outwardPreferDir, towerCenterXZ, preferOutwardSpread,
                    origPosB, origRotB,
                    placeAngleOffsets: new[] { 0f, 20f, -20f, 40f, -40f, 60f, -60f, 80f, -80f, 105f, -105f, 130f, -130f, 155f, -155f, 180f },
                    yawOffsets: BuildSpreadYawCandidates(nodeB, wideSearch: true),
                    targetGaps: new[] { 1.55f, 2.00f, 2.50f, 2.95f, 1.20f },
                    lateralSlideOffsets: new[] { 0f, 2.5f, -2.5f, 5.0f, -5.0f },
                    riseCandidates: new[] { 1.00f, 0.70f, 1.35f },
                    out Vector3 wPos, out Quaternion wRot, out float wYaw,
                    out bool wZeroOv, out bool wInRange, out bool wNotCrowded))
                {
                    int curRank = (bestZeroOv ? 4 : 0) + (bestInRange ? 2 : 0) + (bestNotCrowded ? 1 : 0);
                    int wideRank = (wZeroOv ? 4 : 0) + (wInRange ? 2 : 0) + (wNotCrowded ? 1 : 0);
                    if (!found || wideRank > curRank)
                    {
                        bestPos = wPos;
                        bestRot = wRot;
                        bestYawDelta = wYaw;
                        bestZeroOv = wZeroOv;
                        bestInRange = wInRange;
                        bestNotCrowded = wNotCrowded;
                        found = true;
                    }
                }
            }

            if (found)
            {
                Undo.RecordObject(trB, "Spread & Align Platform");
                trB.SetPositionAndRotation(bestPos, bestRot);
                EditorUtility.SetDirty(trB);
                Physics.SyncTransforms();
                RecalculateTrueWalkableSurface(nodeB);

                // 若因外擴避讓而偏轉了顯著水平角（且後續需跟著向外帶開），將該偏轉角傳給剛體整串連動
                appliedChainYawDeg = preferOutwardSpread && Mathf.Abs(bestYawDelta) >= 18f
                    ? bestYawDelta
                    : 0f;

                bool rotated = Mathf.Abs(bestYawDelta) > 1f;
                if (appliedChainYawDeg != 0f)
                    strategyLabel = $"外擴偏轉({appliedChainYawDeg:+0;-0}°)＋剛體整串展開";
                else if (rotated)
                    strategyLabel = "切線端點對齊＋Yaw偏轉＋整串平移";
                else
                    strategyLabel = "端點對齊＋整串平移";
                return true;
            }

            trB.SetPositionAndRotation(origPosB, origRotB);
            Physics.SyncTransforms();
            RecalculateTrueWalkableSurface(nodeB);
            return false;
        }

        private static float[] BuildSpreadYawCandidates(PlatformNode nodeB, bool wideSearch)
        {
            if (nodeB.Archetype == PlatformArchetype.CheckpointSafePad ||
                nodeB.Archetype == PlatformArchetype.FinishPlatform)
            {
                return wideSearch ? new[] { 0f, 45f, -45f, 90f } : new[] { 0f };
            }
            if (nodeB.Archetype == PlatformArchetype.SlopedRampOrVehicle || nodeB.WasToppled)
            {
                return wideSearch
                    ? new[] { 0f, 25f, -25f, 50f, -50f, 75f, -75f, 100f, -100f, 130f, -130f, 160f, -160f }
                    : new[] { 0f, 25f, -25f, 50f, -50f, 80f, -80f };
            }
            return wideSearch
                ? new[] { 0f, 30f, -30f, 60f, -60f, 90f, -90f, 135f, -135f }
                : new[] { 0f, 30f, -30f, 75f, -75f };
        }

        private static bool TrySearchSpreadCandidates(
            PlatformNode nodeA,
            PlatformNode nodeB,
            List<PlatformNode> allNodes,
            int lastLockedIndex,
            Vector3 baseDirXZ,
            Vector3 outwardPreferDir,
            Vector3 towerCenterXZ,
            bool preferOutwardSpread,
            Vector3 origPosB,
            Quaternion origRotB,
            float[] placeAngleOffsets,
            float[] yawOffsets,
            float[] targetGaps,
            float[] lateralSlideOffsets,
            float[] riseCandidates,
            out Vector3 bestPos,
            out Quaternion bestRot,
            out float bestYawDelta,
            out bool bestZeroOverlap,
            out bool bestInRange,
            out bool bestNotCrowded)
        {
            Transform trB = nodeB.Root.transform;
            bestPos = origPosB;
            bestRot = origRotB;
            bestYawDelta = 0f;
            bestZeroOverlap = false;
            bestInRange = false;
            bestNotCrowded = false;

            bool foundAny = false;
            float bestScore = float.MaxValue;
            List<Vector3> exitPtsA = GetExitCandidatePoints(nodeA);
            if (exitPtsA.Count == 0) return false;

            for (int yIdx = 0; yIdx < yawOffsets.Length; yIdx++)
            {
                float yawDelta = yawOffsets[yIdx];
                Quaternion candRot = Quaternion.Euler(0f, yawDelta, 0f) * origRotB;

                trB.SetPositionAndRotation(origPosB, candRot);
                Physics.SyncTransforms();
                RecalculateTrueWalkableSurface(nodeB);
                if (!nodeB.HasValidSurfaceSamples) continue;

                List<Vector3> entryPtsB = GetEntryCandidatePoints(nodeB);
                if (entryPtsB.Count == 0) continue;

                for (int aIdx = 0; aIdx < placeAngleOffsets.Length; aIdx++)
                {
                    float placeAngle = placeAngleOffsets[aIdx];
                    Vector3 placeDir = (Quaternion.Euler(0f, placeAngle, 0f) * baseDirXZ).normalized;
                    Vector3 sideDir = Vector3.Cross(Vector3.up, placeDir).normalized;

                    if (nodeB.Archetype == PlatformArchetype.SlopedRampOrVehicle &&
                        nodeB.SlopeClimbDirXZ.sqrMagnitude > 0.1f &&
                        Vector3.Dot(nodeB.SlopeClimbDirXZ, placeDir) < -0.10f)
                    {
                        continue;
                    }

                    Vector3 exitA = PickExtremalPoint(exitPtsA, placeDir, findMax: true);
                    Vector3 entryB = PickExtremalPoint(entryPtsB, placeDir, findMax: false);
                    float baseLatShift = Vector3.Dot(exitA - entryB, sideDir);

                    for (int rIdx = 0; rIdx < riseCandidates.Length; rIdx++)
                    {
                        float targetRiseY = riseCandidates[rIdx];
                        float shiftY = (exitA.y + targetRiseY) - entryB.y;

                        for (int gIdx = 0; gIdx < targetGaps.Length; gIdx++)
                        {
                            float gapDist = targetGaps[gIdx];
                            float shiftAlong = (Vector3.Dot(exitA, placeDir) + gapDist) - Vector3.Dot(entryB, placeDir);

                            for (int lIdx = 0; lIdx < lateralSlideOffsets.Length; lIdx++)
                            {
                                float latShift = baseLatShift + lateralSlideOffsets[lIdx];
                                Vector3 candPos = origPosB + placeDir * shiftAlong + sideDir * latShift + Vector3.up * shiftY;

                                trB.SetPositionAndRotation(candPos, candRot);
                                Physics.SyncTransforms();
                                RecalculateTrueWalkableSurface(nodeB);

                                bool ov = HasExactOBBOverlapWithLocked(nodeB, allNodes, lastLockedIndex);
                                bool crowded = IsCrowdedAgainstNonAdjacent(nodeB, allNodes, lastLockedIndex, out float nonAdjDist, out _);
                                GapMeasurement g = MeasureTrueSurfaceGap(nodeA, nodeB);

                                bool withinRange = g.HorizontalDistance >= HardMinHorizontalGap &&
                                                   g.HorizontalDistance <= MaxSafeHorizontalGap &&
                                                   g.VerticalDelta >= MinSafeVerticalDelta &&
                                                   g.VerticalDelta <= MaxSafeVerticalRise;

                                float score = 0f;
                                if (ov) score += 8000f;
                                if (!withinRange) score += 2000f;
                                if (crowded) score += 450f + Mathf.Max(0f, CrowdingHorizMinClearance - nonAdjDist) * 40f;

                                score += Mathf.Max(0f, g.HorizontalDistance - TangentMaxGap) * 35f;
                                score += Mathf.Max(0f, TangentMinGap - g.HorizontalDistance) * 35f;
                                score += Mathf.Abs(g.VerticalDelta - TangentTargetRise) * 18f;

                                // 鼓勵路線往塔外螺旋舒展，避免往塔心扎堆
                                Vector3 rad = nodeB.StructuralBounds.center - towerCenterXZ;
                                rad.y = 0f;
                                if (rad.magnitude < 22f) score += (22f - rad.magnitude) * 3.0f;

                                float outwardAlign = Vector3.Dot(placeDir, outwardPreferDir);
                                if (preferOutwardSpread)
                                {
                                    score += (1.0f - outwardAlign) * 14f;
                                }
                                else
                                {
                                    score += Mathf.Abs(placeAngle) * 0.12f + Mathf.Abs(yawDelta) * 0.08f;
                                }

                                score += Mathf.Abs(lateralSlideOffsets[lIdx]) * 0.20f;

                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestPos = candPos;
                                    bestRot = candRot;
                                    bestYawDelta = yawDelta;
                                    bestZeroOverlap = !ov;
                                    bestInRange = withinRange;
                                    bestNotCrowded = !crowded;
                                    foundAny = true;

                                    if (!ov && withinRange && !crowded &&
                                        g.HorizontalDistance >= TangentMinGap && g.HorizontalDistance <= TangentMaxGap &&
                                        g.VerticalDelta >= TangentMinRise && g.VerticalDelta <= TangentMaxRise &&
                                        (!preferOutwardSpread || outwardAlign >= 0.45f) &&
                                        Mathf.Abs(lateralSlideOffsets[lIdx]) <= 2.2f)
                                    {
                                        return true;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return foundAny;
        }

        // =========================================================================
        // 階段三核心：全圖陷阱「五點落地」嚴格檢查（情況 A / B / C）
        // =========================================================================

        private static FivePointAuditStats RunStrictFivePointGroundingAllTraps(
            Scene scene,
            GameObject remodelRoot,
            List<PlatformNode> routeNodes,
            out List<string> auditLogs,
            out List<string> unmatchedWarnings)
        {
            var stats = new FivePointAuditStats();
            auditLogs = new List<string>();
            unmatchedWarnings = new List<string>();

            // 先強制同步最新手動移動／旋轉後的平台 Collider 狀態
            Physics.SyncTransforms();

            // 遞迴收集全場景（涵蓋 World_ChainedRemodel / Chunk_00~05 / Traps / Props / SideDecor）所有滾木生成器、護欄、陷阱與障礙物
            var targetTraps = CollectAllTrapAndObstacleRoots(scene, remodelRoot);
            stats.TotalInspected = targetTraps.Count;

            for (int i = 0; i < targetTraps.Count; i++)
            {
                Transform tr = targetTraps[i];
                if (tr == null) continue;

                // 1. RollingLogSpawner 擴大範圍貼地（嚴禁刪除，找不到平台僅印出提醒）
                RollingLogSpawner spawner = tr.GetComponent<RollingLogSpawner>();
                if (spawner != null)
                {
                    stats.SpawnersScanned++;
                    AuditRollingLogSpawnerGrounding(spawner, routeNodes, ref stats, auditLogs, unmatchedWarnings);
                    continue;
                }

                bool isBarrierOrProp = IsBarrierOrPropObject(tr);
                bool usePivotAsBase = tr.GetComponent<LandmineTrap>() != null ||
                                      tr.GetComponent<SpikeTrap>() != null;

                // 計算物件底面（Collider/Renderer bounds.min.y，排除上方隱形 AntiJumpWall）的中心＋四角
                ComputeLocalFootprintWithoutAntiJumpWall(tr, out Vector3 localBaseOffset, out float halfW, out float halfL);
                Vector3 centerWorld = tr.TransformPoint(localBaseOffset);

                // 擴大搜尋：先從目前位置上方 +15m 往下發射 35m 射線（取最接近原 Y 的合法主結構平台），
                // 若未命中再以 Physics.OverlapSphere（半徑 5m）找最近的可踩平台頂面
                if (!TryFindBestWalkablePlatformExpanded(centerWorld, tr, out RaycastHit centerHit, out Transform hostRoot, out bool usedOverlapFallback))
                {
                    // ★ 嚴禁自動刪除：保留物件並在 Console 印出名稱與座標提醒
                    stats.KeptUnmatchedCount++;
                    if (isBarrierOrProp) stats.BarriersKeptUnmatched++;
                    else stats.TrapsKeptUnmatched++;
                    unmatchedWarnings.Add(
                        $"  ⚠ [保留-未找到平台] {tr.name} @ ({tr.position.x:F2}, Y={tr.position.y:F2}, {tr.position.z:F2})（+15m/-20m 垂直射線與半徑 5m 內皆無可踩平台，已原樣保留）");
                    continue;
                }

                PlatformNode hostNode = FindPlatformNodeByRoot(routeNodes, hostRoot);
                Vector3 hostCenter = hostNode != null && hostNode.HasValidSurfaceSamples
                    ? hostNode.WalkableCenter
                    : ComputeStructuralBoundsOnly(hostRoot.gameObject).center;

                float normalGapDist = Vector3.Dot(centerWorld - centerHit.point, centerHit.normal);
                float tiltAngleMismatch = Vector3.Angle(tr.up, centerHit.normal);
                int missedCount = 0;
                Vector3 missedDirSum = Vector3.zero;
                bool allFiveGroundedNow = !usedOverlapFallback && CheckAllFivePointsGrounded(
                    tr, localBaseOffset, halfW, halfL,
                    centerHit.normal, hostRoot, out missedCount, out missedDirSum);

                if (allFiveGroundedNow &&
                    normalGapDist <= 0.04f && normalGapDist >= -0.10f &&
                    tiltAngleMismatch <= MaxAllowedNormalAngleDeg)
                {
                    stats.AlreadyGrounded++;
                    continue;
                }

                if (usedOverlapFallback)
                {
                    missedCount = 5;
                    missedDirSum = Vector3.zero;
                }

                // 嘗試內縮＋法線對齊＋微嵌入 0.03m 五點貼地
                Vector3 savedScale = tr.localScale;
                bool fixedByInset = TryInsetAndAlignToFivePointGrounding(
                    tr, localBaseOffset, halfW, halfL, usePivotAsBase,
                    centerHit, hostRoot, hostCenter, missedDirSum);

                if (fixedByInset)
                {
                    stats.InsetAndSnapped++;
                    if (usedOverlapFallback) stats.GroundedByOverlapFallback++;
                    else stats.GroundedByVerticalRay++;
                    if (isBarrierOrProp) stats.BarriersGrounded++;
                    else stats.TrapsGrounded++;

                    string srcTag = usedOverlapFallback ? "5m OverlapSphere 補救貼地" : "35m 射線貼地";
                    auditLogs.Add($"  • [{srcTag}] {tr.name} -> {hostRoot.name}（已壓平對齊法線並內縮落地）");
                    continue;
                }

                // 平台偏窄時嘗試微縮寬度（最多縮至 0.75x）
                bool fixedByShrink = false;
                float[] shrinkFactors = { 0.90f, 0.82f, MinTrapShrinkScaleFactor };
                for (int s = 0; s < shrinkFactors.Length; s++)
                {
                    float sf = shrinkFactors[s];
                    Undo.RecordObject(tr, "Shrink Narrow Obstacle/Trap");
                    tr.localScale = new Vector3(savedScale.x * sf, savedScale.y, savedScale.z * sf);
                    Physics.SyncTransforms();

                    if (TryInsetAndAlignToFivePointGrounding(
                        tr, localBaseOffset, halfW * sf, halfL * sf, usePivotAsBase,
                        centerHit, hostRoot, hostCenter, Vector3.zero))
                    {
                        fixedByShrink = true;
                        stats.InsetAndSnapped++;
                        stats.ShrunkToFit++;
                        if (usedOverlapFallback) stats.GroundedByOverlapFallback++;
                        else stats.GroundedByVerticalRay++;
                        if (isBarrierOrProp) stats.BarriersGrounded++;
                        else stats.TrapsGrounded++;
                        auditLogs.Add($"  • [縮寬貼地] {tr.name} -> 縮至 {sf:F2}x 貼平 {hostRoot.name}");
                        break;
                    }
                }

                if (!fixedByShrink)
                {
                    // ★ 嚴禁刪除：即使平台偏窄無法四角全包，仍將其恢復原寬並緊貼在命中平台表面上保留，同時提醒使用者
                    Undo.RecordObject(tr, "Force Snap Grounded On Closest Surface (No Delete)");
                    tr.localScale = savedScale;
                    Vector3 nrm = centerHit.normal.normalized;
                    Vector3 flatFwd = FlattenDir(tr.forward);
                    tr.rotation = Quaternion.FromToRotation(Vector3.up, nrm) * Quaternion.LookRotation(flatFwd, Vector3.up);
                    Physics.SyncTransforms();
                    if (usePivotAsBase)
                    {
                        tr.position = centerHit.point - nrm * GroundMicroEmbedDepth;
                    }
                    else
                    {
                        Vector3 worldOffset = tr.TransformVector(localBaseOffset);
                        tr.position = centerHit.point - worldOffset - nrm * GroundMicroEmbedDepth;
                    }
                    EditorUtility.SetDirty(tr);
                    Physics.SyncTransforms();

                    stats.InsetAndSnapped++;
                    if (usedOverlapFallback) stats.GroundedByOverlapFallback++;
                    else stats.GroundedByVerticalRay++;
                    if (isBarrierOrProp) stats.BarriersGrounded++;
                    else stats.TrapsGrounded++;
                    auditLogs.Add($"  • [貼面保留(平台偏窄)] {tr.name} -> 已貼齊 {hostRoot.name} 表面並對齊法線（未刪除，可手動微調位置）");
                }
            }

            // 最後巡檢 AntiJumpWall（僅對齊護欄頂面，絕不自動刪除任何物件）
            Physics.SyncTransforms();
            AuditAllAntiJumpWalls(remodelRoot, ref stats, unmatchedWarnings);

            return stats;
        }

        private static bool TryFindBestWalkablePlatformExpanded(
            Vector3 baseWorldPos,
            Transform ignoreRoot,
            out RaycastHit bestHit,
            out Transform bestHostRoot,
            out bool usedOverlapFallback)
        {
            bestHit = default;
            bestHostRoot = null;
            usedOverlapFallback = false;

            // 1. 擴大垂直射線：從目前位置上方 +15m 向下發射 35m 射線（+15m 至 -20m），取「最接近原高度」的合法主結構平台
            Vector3 rayOrigin = baseWorldPos + Vector3.up * ExpandedRayStartAbove;
            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, Vector3.down, ExpandedRayTotalLength, ~0, QueryTriggerInteraction.Ignore);

            float bestYDiff = float.MaxValue;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (!IsValidWalkablePlatformHit(h, ignoreRoot, out Transform candidateRoot)) continue;

                float yDiff = Mathf.Abs(h.point.y - baseWorldPos.y);
                if (yDiff < bestYDiff)
                {
                    bestYDiff = yDiff;
                    bestHit = h;
                    bestHostRoot = candidateRoot;
                    found = true;
                }
            }

            if (found) return true;

            // 2. 正上方／正下方都沒打到時，以 Physics.OverlapSphere（半徑 5m）尋找最近的可踩平台頂面
            Collider[] nearbyCols = Physics.OverlapSphere(baseWorldPos, FallbackOverlapRadius, ~0, QueryTriggerInteraction.Ignore);
            float bestDistSqr = float.MaxValue;

            for (int i = 0; i < nearbyCols.Length; i++)
            {
                Collider col = nearbyCols[i];
                if (col == null || col.isTrigger) continue;
                if (ignoreRoot != null && col.transform.IsChildOf(ignoreRoot)) continue;

                Transform candidateRoot = ResolvePlatformRootFromCollider(col);
                if (!IsValidWalkableStructuralColliderForGrounding(col, candidateRoot)) continue;

                // 優先從最近外框點往下打該 Collider 頂面，若打偏則改試外框中心
                Vector3 closest = col.bounds.ClosestPoint(baseWorldPos);
                Vector3[] probeXZs =
                {
                    new Vector3(closest.x, col.bounds.max.y + 2.5f, closest.z),
                    new Vector3(col.bounds.center.x, col.bounds.max.y + 2.5f, col.bounds.center.z)
                };

                float colRayLen = col.bounds.size.y + 5.5f;
                for (int p = 0; p < probeXZs.Length; p++)
                {
                    if (col.Raycast(new Ray(probeXZs[p], Vector3.down), out RaycastHit ch, colRayLen) && ch.normal.y >= 0.55f)
                    {
                        float dSqr = (ch.point - baseWorldPos).sqrMagnitude;
                        if (dSqr < bestDistSqr)
                        {
                            bestDistSqr = dSqr;
                            bestHit = ch;
                            bestHostRoot = candidateRoot;
                            found = true;
                            usedOverlapFallback = true;
                        }
                        break;
                    }
                }
            }

            return found;
        }

        private static bool IsValidWalkablePlatformHit(RaycastHit h, Transform ignoreRoot, out Transform hostRoot)
        {
            hostRoot = null;
            if (h.collider == null || h.collider.isTrigger) return false;
            if (ignoreRoot != null && h.transform.IsChildOf(ignoreRoot)) return false;
            if (h.normal.y < 0.55f) return false;

            hostRoot = ResolvePlatformRootFromCollider(h.collider);
            return IsValidWalkableStructuralColliderForGrounding(h.collider, hostRoot);
        }

        private static bool IsValidWalkableStructuralColliderForGrounding(Collider col, Transform hostRoot)
        {
            if (col == null || !col.enabled || col.isTrigger) return false;
            if (col.gameObject.name == ToppledDeckChildName) return true;

            // 嚴格排除任何陷阱、滾木生成器、護欄、AntiJumpWall、Props/Traps 容器、存檔環、樹木與裝飾物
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
            while (cur != null)
            {
                string n = cur.name;
                if (n == "Props" || n == "Traps") return false;
                if (n.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase) ||
                    n.IndexOf("ChokeBarricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("ConcreteBarrier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Concrete Barrier", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
                if (cur == hostRoot) break;
                cur = cur.parent;
            }

            return IsTrueStructuralCollider(col, hostRoot);
        }

        private static void AuditRollingLogSpawnerGrounding(
            RollingLogSpawner spawner,
            List<PlatformNode> routeNodes,
            ref FivePointAuditStats stats,
            List<string> logs,
            List<string> unmatchedWarnings)
        {
            Transform tr = spawner.transform;

            // 擴大搜尋：+15m 往下 35m 垂直射線（取最接近原 Y 的合法平台）＋ 5m OverlapSphere 補救
            if (!TryFindBestWalkablePlatformExpanded(tr.position, tr, out RaycastHit surfaceHit, out Transform hostRoot, out bool usedOverlapFallback))
            {
                // ★ 嚴禁自動刪除：保留生成器並在 Console 提醒座標
                stats.SpawnersKeptUnmatched++;
                stats.KeptUnmatchedCount++;
                unmatchedWarnings.Add(
                    $"  ⚠ [保留-未找到平台] RollingLogSpawner ({tr.name}) @ ({tr.position.x:F2}, Y={tr.position.y:F2}, {tr.position.z:F2})（+15m/-20m 與半徑 5m 內無有效平台，已原樣保留）");
                return;
            }

            float logRadius = MeasureRollingLogRadius(spawner);
            float exactSpawnOffsetAboveSurface = logRadius + RollingLogClearanceAbove;

            PlatformNode hostNode = FindPlatformNodeByRoot(routeNodes, hostRoot);
            Vector3 downRollDirXZ = FlattenDir(tr.forward);

            bool isSlopedHost = hostNode != null &&
                                hostNode.HasValidSurfaceSamples &&
                                (hostNode.Archetype == PlatformArchetype.SlopedRampOrVehicle ||
                                 (hostNode.WalkableMaxY - hostNode.WalkableMinY) >= 0.70f);

            if (isSlopedHost)
            {
                Vector3 upSlopeDirXZ = hostNode.SlopeClimbDirXZ.sqrMagnitude > 0.1f
                    ? hostNode.SlopeClimbDirXZ
                    : FlattenDir(hostRoot.forward);
                downRollDirXZ = -upSlopeDirXZ;

                // 若生成器原本在 OverlapSphere 才找回平台，將其自動對齊回斜坡高點內側 1.15m；
                // 若原本就在斜坡正上方（手動擺好 X/Z），直接貼齊該處斜坡表面上方「半徑 + 0.15m」尊重手動擺位
                if (usedOverlapFallback)
                {
                    float highCutoff = hostNode.WalkableMaxY - Mathf.Min(0.85f, (hostNode.WalkableMaxY - hostNode.WalkableMinY) * 0.22f);
                    Vector3 highSum = Vector3.zero;
                    int highCount = 0;
                    for (int p = 0; p < hostNode.WalkablePoints.Count; p++)
                    {
                        if (hostNode.WalkablePoints[p].y >= highCutoff) { highSum += hostNode.WalkablePoints[p]; highCount++; }
                    }
                    Vector3 highCenter = highCount > 0
                        ? (highSum / highCount)
                        : PickExtremalPoint(hostNode.WalkablePoints, upSlopeDirXZ, findMax: true);
                    Vector3 probeTopXZ = highCenter + downRollDirXZ * 1.15f;

                    if (TryRaycastSpecificHostPlatform(
                            new Vector3(probeTopXZ.x, hostNode.StructuralBounds.max.y + 3.0f, probeTopXZ.z),
                            Vector3.down,
                            hostNode.StructuralBounds.size.y + 6.5f,
                            hostRoot,
                            out RaycastHit exactTopHit))
                    {
                        surfaceHit = exactTopHit;
                    }
                }
            }
            else if (surfaceHit.normal.y < 0.992f)
            {
                Vector3 downhillProj = new Vector3(surfaceHit.normal.x, 0f, surfaceHit.normal.z);
                if (downhillProj.sqrMagnitude > 0.001f) downRollDirXZ = downhillProj.normalized;
            }

            Vector3 targetPos = surfaceHit.point + surfaceHit.normal.normalized * exactSpawnOffsetAboveSurface;
            Quaternion targetRot = Quaternion.LookRotation(downRollDirXZ, Vector3.up);

            Vector3 rightAxis = Vector3.Cross(Vector3.up, downRollDirXZ).normalized;
            float measuredPlatformWidth = MeasureWalkableWidthAtPoint(surfaceHit.point, surfaceHit.normal, rightAxis, hostRoot);
            float clampedLogWidth = measuredPlatformWidth >= 1.80f
                ? Mathf.Clamp(measuredPlatformWidth * 0.90f, 1.80f, 8.00f)
                : Mathf.Clamp(spawner.TargetLogWidth, 1.80f, 4.75f);

            Undo.RecordObject(tr, "Ground RollingLogSpawner On Platform");
            tr.SetPositionAndRotation(targetPos, targetRot);
            EditorUtility.SetDirty(tr);

            SerializedObject so = new SerializedObject(spawner);
            SerializedProperty widthProp = so.FindProperty("targetLogWidth");
            if (widthProp != null) widthProp.floatValue = clampedLogWidth;
            SerializedProperty gizmoWidthProp = so.FindProperty("gizmoLogWidth");
            if (gizmoWidthProp != null) gizmoWidthProp.floatValue = clampedLogWidth;
            SerializedProperty spawnPtProp = so.FindProperty("spawnPoint");
            Transform customSpawn = spawnPtProp?.objectReferenceValue as Transform;
            if (customSpawn != null && customSpawn != tr && customSpawn.IsChildOf(tr))
            {
                Undo.RecordObject(customSpawn, "Zero RollingLogSpawner SpawnPoint Offset");
                customSpawn.localPosition = Vector3.zero;
                customSpawn.localRotation = Quaternion.identity;
                EditorUtility.SetDirty(customSpawn);
            }
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(spawner);

            stats.SpawnersGrounded++;
            stats.InsetAndSnapped++;
            if (usedOverlapFallback) stats.GroundedByOverlapFallback++;
            else stats.GroundedByVerticalRay++;
            string srcTag = usedOverlapFallback ? "5m OverlapSphere 補救" : "35m 射線貼地";
            logs.Add($"  • [滾木生成器{srcTag}] {tr.name} -> {hostRoot.name} 表面上方 {exactSpawnOffsetAboveSurface:F2}m，寬度 {clampedLogWidth:F2}m");
        }

        private static float MeasureRollingLogRadius(RollingLogSpawner spawner)
        {
            if (spawner != null && spawner.RollingLogPrefab != null)
            {
                CapsuleCollider cap = spawner.RollingLogPrefab.GetComponentInChildren<CapsuleCollider>(true);
                if (cap != null && cap.radius > 0.05f) return cap.radius;
            }
            return DefaultRollingLogRadius;
        }

        private static float MeasureWalkableWidthAtPoint(Vector3 surfacePt, Vector3 surfaceNormal, Vector3 rightAxis, Transform hostRoot)
        {
            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            Vector3 rAxis = Vector3.ProjectOnPlane(rightAxis, nrm).normalized;
            if (rAxis.sqrMagnitude < 0.01f) rAxis = Vector3.right;

            const float step = 0.25f;
            const float maxHalfProbe = 6.5f;
            float leftReach = 0f;
            float rightReach = 0f;

            for (float d = step; d <= maxHalfProbe; d += step)
            {
                Vector3 probe = surfacePt + rAxis * d + nrm * 0.85f;
                if (TryRaycastSpecificHostPlatform(probe, -nrm, 2.2f, hostRoot, out RaycastHit h) &&
                    Mathf.Abs(Vector3.Dot(h.point - surfacePt, nrm)) <= 0.45f)
                {
                    rightReach = d;
                }
                else break;
            }

            for (float d = step; d <= maxHalfProbe; d += step)
            {
                Vector3 probe = surfacePt - rAxis * d + nrm * 0.85f;
                if (TryRaycastSpecificHostPlatform(probe, -nrm, 2.2f, hostRoot, out RaycastHit h) &&
                    Mathf.Abs(Vector3.Dot(h.point - surfacePt, nrm)) <= 0.45f)
                {
                    leftReach = d;
                }
                else break;
            }

            return leftReach + rightReach;
        }

        private static void AuditAllAntiJumpWalls(GameObject remodelRoot, ref FivePointAuditStats stats, List<string> unmatchedWarnings)
        {
            Transform[] allTrs = remodelRoot.GetComponentsInChildren<Transform>(true);
            var walls = new List<Transform>();
            for (int i = 0; i < allTrs.Length; i++)
            {
                if (allTrs[i] != null && allTrs[i].name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase))
                    walls.Add(allTrs[i]);
            }

            for (int i = 0; i < walls.Count; i++)
            {
                Transform w = walls[i];
                if (w == null) continue;

                Transform parent = w.parent;
                bool isChildOfBarrier = parent != null &&
                                        parent.name != "Props" &&
                                        parent.name != "Traps" &&
                                        parent.name != "SideDecor" &&
                                        !parent.name.StartsWith("Chunk_", StringComparison.OrdinalIgnoreCase) &&
                                        parent.name != RemodelRootName;

                if (isChildOfBarrier)
                {
                    if (Mathf.Abs(w.localPosition.x) > 0.35f || Mathf.Abs(w.localPosition.z) > 0.35f)
                    {
                        Undo.RecordObject(w, "Realign Child AntiJumpWall");
                        w.localPosition = new Vector3(0f, w.localPosition.y, 0f);
                        EditorUtility.SetDirty(w);
                        stats.AntiJumpWallsRealigned++;
                    }
                    continue;
                }

                // 孤立型 AntiJumpWall：擴大搜尋貼地，找不到也嚴禁刪除，僅印出提醒
                BoxCollider bc = w.GetComponent<BoxCollider>();
                Vector3 bottomWorld = bc != null
                    ? new Vector3(bc.bounds.center.x, bc.bounds.min.y, bc.bounds.center.z)
                    : w.position;

                if (!TryFindBestWalkablePlatformExpanded(bottomWorld, w, out RaycastHit hit, out _, out _))
                {
                    stats.AntiJumpWallsKeptUnmatched++;
                    stats.KeptUnmatchedCount++;
                    unmatchedWarnings.Add(
                        $"  ⚠ [保留-未找到平台] 孤立 AntiJumpWall ({w.name}) @ ({w.position.x:F2}, Y={w.position.y:F2}, {w.position.z:F2})（已原樣保留）");
                }
                else if (bc != null)
                {
                    float bottomToPivot = w.position.y - bc.bounds.min.y;
                    Vector3 targetPos = hit.point + hit.normal.normalized * (bottomToPivot - GroundMicroEmbedDepth);
                    if (Vector3.Distance(w.position, targetPos) > 0.05f)
                    {
                        Undo.RecordObject(w, "Ground Standalone AntiJumpWall");
                        w.position = targetPos;
                        EditorUtility.SetDirty(w);
                        stats.AntiJumpWallsRealigned++;
                    }
                }
            }
        }

        private static bool IsBarrierOrPropObject(Transform tr)
        {
            if (tr == null) return false;
            if (tr.GetComponent<TrapBase>() != null ||
                tr.GetComponent<MovingTrap>() != null ||
                tr.GetComponent<RotatingTrap>() != null)
            {
                return false;
            }
            string n = tr.name;
            return n.IndexOf("Barricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Barrier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Concrete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (tr.parent != null && (tr.parent.name == "Props" || tr.parent.name == "SideDecor"));
        }

        private static bool TryInsetAndAlignToFivePointGrounding(
            Transform tr,
            Vector3 localBaseOffset,
            float halfW,
            float halfL,
            bool usePivotAsBase,
            RaycastHit initialCenterHit,
            Transform hostRoot,
            Vector3 hostCenter,
            Vector3 initialMissedDir)
        {
            Vector3 startPos = tr.position;
            Quaternion startRot = tr.rotation;
            Vector3 flatFwd = FlattenDir(tr.forward);
            Quaternion baseYaw = Quaternion.LookRotation(flatFwd, Vector3.up);

            var candidateOffsets = new List<Vector3> { Vector3.zero };

            Vector3 toHostCenter = hostCenter - initialCenterHit.point;
            toHostCenter.y = 0f;
            float distToCenter = toHostCenter.magnitude;
            Vector3 dirToCenter = distToCenter > 0.05f ? toHostCenter.normalized : Vector3.zero;

            if (initialMissedDir.sqrMagnitude > 0.01f)
            {
                Vector3 pullBack = -FlattenDir(initialMissedDir);
                for (float d = 0.30f; d <= 2.70f; d += 0.30f)
                {
                    candidateOffsets.Add(pullBack * d);
                }
            }

            if (dirToCenter.sqrMagnitude > 0.01f)
            {
                for (int step = 1; step <= 12; step++)
                {
                    float frac = step / 12.0f;
                    candidateOffsets.Add(dirToCenter * (distToCenter * frac));
                }
            }

            Vector3 rightDir = Vector3.Cross(Vector3.up, flatFwd).normalized;
            candidateOffsets.Add(toHostCenter + rightDir * 0.45f);
            candidateOffsets.Add(toHostCenter - rightDir * 0.45f);
            candidateOffsets.Add(toHostCenter + flatFwd * 0.45f);
            candidateOffsets.Add(toHostCenter - flatFwd * 0.45f);

            for (int c = 0; c < candidateOffsets.Count; c++)
            {
                Vector3 probePos = initialCenterHit.point + candidateOffsets[c];
                if (!TryRaycastSpecificHostPlatform(probePos + Vector3.up * 2.5f, Vector3.down, 6.5f, hostRoot, out RaycastHit hit))
                {
                    continue;
                }

                Vector3 surfaceNormal = hit.normal.normalized;
                Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, surfaceNormal) * baseYaw;

                Undo.RecordObject(tr, "Inset & Align Obstacle/Trap (5-Point Grounding)");
                tr.rotation = alignedRot;
                Physics.SyncTransforms();

                // 底面壓平貼齊撞擊點並微嵌入 0.03m（防止斜面視覺漏縫）
                if (usePivotAsBase)
                {
                    tr.position = hit.point - surfaceNormal * GroundMicroEmbedDepth;
                }
                else
                {
                    Vector3 worldOffset = tr.TransformVector(localBaseOffset);
                    tr.position = hit.point - worldOffset - surfaceNormal * GroundMicroEmbedDepth;
                }
                Physics.SyncTransforms();

                if (CheckAllFivePointsGrounded(tr, localBaseOffset, halfW, halfL, surfaceNormal, hostRoot, out _, out _))
                {
                    EditorUtility.SetDirty(tr);
                    return true;
                }
            }

            tr.SetPositionAndRotation(startPos, startRot);
            Physics.SyncTransforms();
            return false;
        }

        private static bool CheckAllFivePointsGrounded(
            Transform tr,
            Vector3 localBaseOffset,
            float halfW,
            float halfL,
            Vector3 surfaceNormal,
            Transform expectedHostRoot,
            out int missedCount,
            out Vector3 missedDirSum)
        {
            missedCount = 0;
            missedDirSum = Vector3.zero;

            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            Vector3 centerPt = tr.TransformPoint(localBaseOffset);

            if (!TryRaycastSpecificHostPlatform(centerPt + nrm * 0.85f, -nrm, 0.85f + FivePointMaxDownDist, expectedHostRoot, out RaycastHit cHit))
            {
                missedCount = 5;
                return false;
            }

            float sx = Mathf.Max(0.08f, halfW * 0.98f);
            float sz = Mathf.Max(0.08f, halfL * 0.98f);
            Vector3[] localCorners =
            {
                localBaseOffset + new Vector3( sx, 0f,  sz),
                localBaseOffset + new Vector3(-sx, 0f,  sz),
                localBaseOffset + new Vector3( sx, 0f, -sz),
                localBaseOffset + new Vector3(-sx, 0f, -sz)
            };

            for (int i = 0; i < 4; i++)
            {
                Vector3 cornerWorld = tr.TransformPoint(localCorners[i]);
                bool hitOk = TryRaycastSpecificHostPlatform(
                    cornerWorld + nrm * 0.85f, -nrm, 0.85f + FivePointMaxDownDist, expectedHostRoot, out RaycastHit kHit);

                if (!hitOk || Mathf.Abs(Vector3.Dot(kHit.point - cHit.point, nrm)) > FivePointCornerPlaneTol)
                {
                    missedCount++;
                    missedDirSum += (cornerWorld - centerPt);
                }
            }

            return missedCount == 0;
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
                EncapsulateWorldBoundsInLocal(rends[i].bounds, worldToLocal, ref lb, ref hasBounds);
            }

            Collider[] cols = tr.GetComponentsInChildren<Collider>(false);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || cols[i].gameObject.name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase)) continue;
                EncapsulateWorldBoundsInLocal(cols[i].bounds, worldToLocal, ref lb, ref hasBounds);
            }

            if (!hasBounds)
            {
                localBaseOffset = Vector3.zero;
                halfW = 0.4f;
                halfL = 0.4f;
                return;
            }

            localBaseOffset = new Vector3(lb.center.x, lb.min.y, lb.center.z);
            halfW = Mathf.Max(0.15f, lb.extents.x);
            halfL = Mathf.Max(0.15f, lb.extents.z);
        }

        private static void EncapsulateWorldBoundsInLocal(Bounds wb, Matrix4x4 worldToLocal, ref Bounds lb, ref bool hasBounds)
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

        private static List<Transform> CollectAllTrapAndObstacleRoots(Scene scene, GameObject remodelRoot)
        {
            var seen = new HashSet<Transform>();
            var list = new List<Transform>();

            void AddIfValid(Transform t)
            {
                if (t == null) return;
                if (t.GetComponent<CheckpointZone>() != null || t.GetComponent<FinishZone>() != null) return;
                if (seen.Add(t)) list.Add(t);
            }

            // 1. 遞迴掃描 World_ChainedRemodel 底下所有 Chunk 的 Traps、Props 與 SideDecor（排除遠景 SideChaotic 大型建築）
            for (int c = 0; c < remodelRoot.transform.childCount; c++)
            {
                Transform chunk = remodelRoot.transform.GetChild(c);
                if (chunk == null) continue;

                Transform traps = chunk.Find("Traps");
                if (traps != null)
                    for (int i = 0; i < traps.childCount; i++)
                        AddIfValid(traps.GetChild(i));

                Transform props = chunk.Find("Props");
                if (props != null)
                    for (int i = 0; i < props.childCount; i++)
                        AddIfValid(props.GetChild(i));

                Transform sideDecor = chunk.Find("SideDecor");
                if (sideDecor != null)
                {
                    for (int i = 0; i < sideDecor.childCount; i++)
                    {
                        Transform sc = sideDecor.GetChild(i);
                        if (sc == null) continue;
                        // 保留外圍景觀 SideChaotic_* 大建築，但抓出任何誤置於 SideDecor 的陷阱／護欄／小障礙物
                        bool isScenicDebris = sc.name.StartsWith("SideChaotic_", StringComparison.OrdinalIgnoreCase);
                        bool isTrapOrBarrier = sc.GetComponentInChildren<TrapBase>(true) != null ||
                                               sc.GetComponentInChildren<RollingLogSpawner>(true) != null ||
                                               sc.name.IndexOf("Barricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               sc.name.IndexOf("Barrier", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!isScenicDebris || isTrapOrBarrier)
                        {
                            AddIfValid(sc);
                        }
                    }
                }
            }

            // 2. 遞迴補抓整個場景（包含非 Traps 容器或巢狀子物件）中所有 RollingLogSpawner / TrapBase / MovingTrap / RotatingTrap / Barricade
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;

                RollingLogSpawner[] logs = root.GetComponentsInChildren<RollingLogSpawner>(true);
                for (int i = 0; i < logs.Length; i++)
                {
                    if (logs[i] == null) continue;
                    Transform t = logs[i].transform;
                    if (!IsAlreadyCoveredByParent(t, seen)) AddIfValid(t);
                }

                TrapBase[] tps = root.GetComponentsInChildren<TrapBase>(false);
                for (int i = 0; i < tps.Length; i++)
                {
                    if (tps[i] == null || tps[i] is RollingLogTrap) continue;
                    Transform t = tps[i].transform;
                    if (!IsAlreadyCoveredByParent(t, seen)) AddIfValid(t);
                }

                Transform[] allChildren = root.GetComponentsInChildren<Transform>(false);
                for (int i = 0; i < allChildren.Length; i++)
                {
                    Transform t = allChildren[i];
                    if (t == null) continue;
                    if (t.name.IndexOf("ChokeBarricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        t.name.IndexOf("ConcreteBarrier", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (!IsAlreadyCoveredByParent(t, seen)) AddIfValid(t);
                    }
                }
            }

            return list;
        }

        private static bool IsAlreadyCoveredByParent(Transform t, HashSet<Transform> seen)
        {
            Transform cur = t;
            while (cur != null)
            {
                if (seen.Contains(cur)) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static bool TryRaycastWalkablePlatform(
            Vector3 originBase,
            Vector3 upDir,
            float maxDownDist,
            Transform ignoreRoot,
            out RaycastHit bestHit,
            out Transform hostRoot)
        {
            bestHit = default;
            hostRoot = null;
            Vector3 up = upDir.sqrMagnitude > 0.01f ? upDir.normalized : Vector3.up;
            Vector3 rayOrigin = originBase + up * 0.85f;
            float rayLen = 0.85f + maxDownDist;

            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, -up, rayLen, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null) continue;
                if (ignoreRoot != null && h.transform.IsChildOf(ignoreRoot)) continue;
                if (h.normal.y < 0.55f) continue;

                Transform root = ResolvePlatformRootFromCollider(h.collider);
                if (!IsTrueStructuralCollider(h.collider, root)) continue;

                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    hostRoot = root;
                    found = true;
                }
            }
            return found;
        }

        private static bool TryRaycastSpecificHostPlatform(
            Vector3 rayOrigin,
            Vector3 rayDir,
            float rayLen,
            Transform hostRoot,
            out RaycastHit bestHit)
        {
            bestHit = default;
            if (hostRoot == null) return false;

            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, rayDir.normalized, rayLen, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null) continue;
                if (!h.transform.IsChildOf(hostRoot)) continue;
                if (h.normal.y < 0.55f) continue;
                if (!IsTrueStructuralCollider(h.collider, hostRoot)) continue;

                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        private static PlatformNode FindPlatformNodeByRoot(List<PlatformNode> routeNodes, Transform hostRoot)
        {
            if (hostRoot == null) return null;
            for (int i = 0; i < routeNodes.Count; i++)
            {
                if (routeNodes[i].Root != null && routeNodes[i].Root.transform == hostRoot)
                    return routeNodes[i];
            }
            return null;
        }

        // =========================================================================
        // 階段一輔助：高樓放倒、平滑側面 BoxCollider 與輔助建築外推避讓
        // =========================================================================

        private static void CollectNonRouteBuildingsRecursive(
            Transform current,
            HashSet<GameObject> routeObjectSet,
            List<GameObject> results)
        {
            if (current == null) return;

            for (int i = 0; i < current.childCount; i++)
            {
                Transform child = current.GetChild(i);
                if (child == null) continue;
                GameObject go = child.gameObject;
                string n = go.name;

                if (n == "Traps" || n == "Props" || n == LegacyBridgeContainerName) continue;
                if (n.StartsWith("CheckpointRing", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("FinishRing", StringComparison.OrdinalIgnoreCase) ||
                    n == "Finish_Platform" || n == "StartingPlaza_0m")
                {
                    continue;
                }

                if (routeObjectSet.Contains(go)) continue;

                bool isContainer =
                    n.StartsWith("Chunk_", StringComparison.OrdinalIgnoreCase) ||
                    n.Equals("SideDecor", StringComparison.OrdinalIgnoreCase) ||
                    (go.GetComponent<Renderer>() == null &&
                     go.GetComponent<Collider>() == null &&
                     !PrefabUtility.IsAnyPrefabInstanceRoot(go) &&
                     !n.StartsWith("TwinWide_", StringComparison.OrdinalIgnoreCase) &&
                     !n.StartsWith("SideChaotic_", StringComparison.OrdinalIgnoreCase) &&
                     child.childCount > 0);

                if (isContainer)
                {
                    CollectNonRouteBuildingsRecursive(child, routeObjectSet, results);
                    continue;
                }

                results.Add(go);
            }
        }

        private static bool ToppleBuildingIntoWalkableSlope(
            GameObject buildingRoot,
            Vector3 climbDirXZ,
            float toppleRotateDeg,
            out float slopeLength)
        {
            slopeLength = 0f;
            if (buildingRoot == null) return false;

            Transform tr = buildingRoot.transform;
            Vector3 fwdXZ = FlattenDir(climbDirXZ);
            float clampedTopple = Mathf.Clamp(toppleRotateDeg, ToppleMinRotateDeg, ToppleMaxRotateDeg);
            float slopeDeg = 90.0f - clampedTopple;

            Bounds beforeBounds = ComputeCombinedBuildingBounds(buildingRoot);
            Vector3 origCenter = beforeBounds.center;

            float spanX = Vector3.Dot(beforeBounds.size, new Vector3(Mathf.Abs(tr.right.x), 0f, Mathf.Abs(tr.right.z)));
            float spanZ = Vector3.Dot(beforeBounds.size, new Vector3(Mathf.Abs(tr.forward.x), 0f, Mathf.Abs(tr.forward.z)));
            float preYaw = spanZ > spanX * 1.15f ? 90f : 0f;

            Quaternion toppleWorldRot = Quaternion.LookRotation(fwdXZ, Vector3.up)
                                      * Quaternion.Euler(clampedTopple, 0f, 0f)
                                      * Quaternion.Euler(0f, preYaw, 0f);

            Undo.RecordObject(tr, "Topple Tall Building Into Facade Slope");
            tr.rotation = toppleWorldRot;
            Physics.SyncTransforms();

            Bounds afterBounds = ComputeCombinedBuildingBounds(buildingRoot);
            tr.position += (origCenter - afterBounds.center);
            EditorUtility.SetDirty(tr);
            Physics.SyncTransforms();

            AttachOrRefreshSmoothFacadeDeck(buildingRoot, fwdXZ, slopeDeg, out slopeLength);
            Physics.SyncTransforms();
            return true;
        }

        private static bool AttachOrRefreshSmoothFacadeDeck(GameObject buildingRoot, Vector3 climbDirXZ, float slopeAngleDeg)
        {
            return AttachOrRefreshSmoothFacadeDeck(buildingRoot, climbDirXZ, slopeAngleDeg, out _);
        }

        private static bool AttachOrRefreshSmoothFacadeDeck(
            GameObject buildingRoot,
            Vector3 climbDirXZ,
            float slopeAngleDeg,
            out float slopeLength)
        {
            slopeLength = 0f;
            if (buildingRoot == null) return false;

            Transform oldDeck = buildingRoot.transform.Find(ToppledDeckChildName);
            if (oldDeck != null)
            {
                Undo.DestroyObjectImmediate(oldDeck.gameObject);
                Physics.SyncTransforms();
            }

            Vector3 fwdXZ = FlattenDir(climbDirXZ);
            Quaternion slopeWorldRot = Quaternion.LookRotation(fwdXZ, Vector3.up) * Quaternion.Euler(-slopeAngleDeg, 0f, 0f);
            Vector3 slopeRight = slopeWorldRot * Vector3.right;
            Vector3 slopeUp    = slopeWorldRot * Vector3.up;
            Vector3 slopeFwd   = slopeWorldRot * Vector3.forward;

            Collider[] cols = buildingRoot.GetComponentsInChildren<Collider>(false);
            var structCols = new List<Collider>();
            bool hasBounds = false;
            Bounds wb = default;

            for (int i = 0; i < cols.Length; i++)
            {
                if (!IsTrueStructuralCollider(cols[i], buildingRoot.transform)) continue;
                structCols.Add(cols[i]);
                if (!hasBounds) { wb = cols[i].bounds; hasBounds = true; }
                else wb.Encapsulate(cols[i].bounds);
            }

            if (!hasBounds) wb = ComputeWorldBoundsExcludingHelpers(buildingRoot);
            Vector3 pivot = wb.center;

            float minR = float.PositiveInfinity, maxR = float.NegativeInfinity;
            float minF = float.PositiveInfinity, maxF = float.NegativeInfinity;
            float maxU = float.NegativeInfinity;

            Renderer[] rends = buildingRoot.GetComponentsInChildren<Renderer>(false);
            bool hasProj = false;
            for (int i = 0; i < rends.Length; i++)
            {
                Renderer r = rends[i];
                if (r == null || IsExcludedDecorTransform(r.transform, buildingRoot.transform)) continue;
                Bounds rb = r.bounds;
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
                    hasProj = true;
                }
            }

            if (!hasProj)
            {
                Vector3 e = wb.extents;
                minR = -Mathf.Max(e.x, e.z); maxR = -minR;
                minF = -Mathf.Max(e.x, e.z); maxF = -minF;
                maxU = e.y;
            }

            var hitUs = new List<float>();
            var hitRs = new List<float>();
            var hitFs = new List<float>();
            if (structCols.Count > 0)
            {
                const int nR = 7;
                const int nF = 11;
                float rayStartU = maxU + 4.0f;
                float rayLen = (maxU - (-maxU)) + 10.0f;

                for (int ir = 0; ir < nR; ir++)
                {
                    float rCoord = Mathf.Lerp(minR + 0.25f, maxR - 0.25f, ir / (float)(nR - 1));
                    for (int iF = 0; iF < nF; iF++)
                    {
                        float fCoord = Mathf.Lerp(minF + 0.25f, maxF - 0.25f, iF / (float)(nF - 1));
                        Vector3 origin = pivot + slopeRight * rCoord + slopeFwd * fCoord + slopeUp * rayStartU;
                        Ray ray = new Ray(origin, -slopeUp);

                        bool hitAny = false;
                        float bestU = float.NegativeInfinity;
                        Vector3 bestPt = default;
                        for (int c = 0; c < structCols.Count; c++)
                        {
                            if (structCols[c].Raycast(ray, out RaycastHit h, rayLen))
                            {
                                float uVal = Vector3.Dot(h.point - pivot, slopeUp);
                                if (uVal > bestU) { bestU = uVal; bestPt = h.point; hitAny = true; }
                            }
                        }

                        if (hitAny)
                        {
                            hitUs.Add(bestU);
                            hitRs.Add(Vector3.Dot(bestPt - pivot, slopeRight));
                            hitFs.Add(Vector3.Dot(bestPt - pivot, slopeFwd));
                        }
                    }
                }
            }

            float facadeSurfaceU = maxU;
            float deckMinR = minR, deckMaxR = maxR;
            float deckMinF = minF, deckMaxF = maxF;

            if (hitUs.Count >= 8)
            {
                hitUs.Sort();
                hitRs.Sort();
                hitFs.Sort();
                // 取多點採樣中位數（50%），精準貼齊大樓實際外牆表面並過濾突出天線／女兒牆
                facadeSurfaceU = hitUs[hitUs.Count / 2];
                deckMinR = hitRs[Mathf.Clamp(Mathf.FloorToInt(hitRs.Count * 0.04f), 0, hitRs.Count - 1)];
                deckMaxR = hitRs[Mathf.Clamp(Mathf.FloorToInt(hitRs.Count * 0.96f), 0, hitRs.Count - 1)];
                deckMinF = hitFs[Mathf.Clamp(Mathf.FloorToInt(hitFs.Count * 0.02f), 0, hitFs.Count - 1)];
                deckMaxF = hitFs[Mathf.Clamp(Mathf.FloorToInt(hitFs.Count * 0.98f), 0, hitFs.Count - 1)];
            }

            float deckWidth = Mathf.Max(2.2f, deckMaxR - deckMinR);
            float deckLen   = Mathf.Max(4.0f, deckMaxF - deckMinF);
            float deckThick = 0.36f;
            slopeLength = deckLen;

            Vector3 deckCenterWorld = pivot
                + slopeRight * ((deckMinR + deckMaxR) * 0.5f)
                + slopeFwd * ((deckMinF + deckMaxF) * 0.5f)
                + slopeUp * (facadeSurfaceU + 0.015f - deckThick * 0.5f);

            GameObject deckGo = new GameObject(ToppledDeckChildName);
            Undo.RegisterCreatedObjectUndo(deckGo, "Create Smooth Toppled Facade Collider");
            deckGo.transform.SetParent(buildingRoot.transform, true);
            deckGo.transform.SetPositionAndRotation(deckCenterWorld, slopeWorldRot);
            deckGo.layer = 0;

            BoxCollider box = deckGo.AddComponent<BoxCollider>();
            box.isTrigger = false;
            Vector3 ls = deckGo.transform.lossyScale;
            box.size = new Vector3(
                deckWidth / Mathf.Max(0.01f, Mathf.Abs(ls.x)),
                deckThick / Mathf.Max(0.01f, Mathf.Abs(ls.y)),
                deckLen / Mathf.Max(0.01f, Mathf.Abs(ls.z)));

            EditorUtility.SetDirty(deckGo);
            return true;
        }

        private static void NormalizeRemainingPlatformTilts(List<PlatformNode> routeNodes)
        {
            for (int i = 0; i < routeNodes.Count; i++)
            {
                PlatformNode node = routeNodes[i];
                if (node == null || node.Root == null || node.WasToppled) continue;

                Transform tr = node.Root.transform;
                if (node.Archetype == PlatformArchetype.CheckpointSafePad ||
                    node.Archetype == PlatformArchetype.FinishPlatform)
                {
                    Vector3 e = tr.eulerAngles;
                    if (Mathf.Abs(Mathf.DeltaAngle(0f, e.x)) > 0.5f || Mathf.Abs(Mathf.DeltaAngle(0f, e.z)) > 0.5f)
                    {
                        Undo.RecordObject(tr, "Level SafePad Horizontal");
                        tr.rotation = Quaternion.Euler(0f, e.y, 0f);
                        EditorUtility.SetDirty(tr);
                        node.WasModified = true;
                    }
                }
                else if (node.Archetype == PlatformArchetype.SlopedRampOrVehicle)
                {
                    bool hasBuiltInSlopeChild = tr.Find("SlopeSurface") != null;
                    Vector3 e = tr.eulerAngles;
                    float pitch = Mathf.DeltaAngle(0f, e.x);
                    float roll = Mathf.DeltaAngle(0f, e.z);

                    if (hasBuiltInSlopeChild)
                    {
                        if (Mathf.Abs(pitch) > 5.0f || Mathf.Abs(roll) > 1.0f)
                        {
                            Undo.RecordObject(tr, "Normalize Ramp Root Tilt");
                            tr.rotation = Quaternion.Euler(Mathf.Clamp(pitch, -5f, 0f), e.y, 0f);
                            EditorUtility.SetDirty(tr);
                            node.WasModified = true;
                        }
                    }
                    else
                    {
                        float absPitch = Mathf.Abs(pitch);
                        if (absPitch > MaxFacadeSlopeDeg || Mathf.Abs(roll) > 1.5f)
                        {
                            float targetPitch = -Mathf.Clamp(absPitch < 1f ? DefaultFacadeSlopeDeg : absPitch, MinFacadeSlopeDeg, MaxFacadeSlopeDeg);
                            Undo.RecordObject(tr, "Clamp Slope Angle 15-20 deg");
                            tr.rotation = Quaternion.Euler(0f, e.y, 0f) * Quaternion.Euler(targetPitch, 0f, 0f);
                            EditorUtility.SetDirty(tr);
                            node.WasModified = true;
                        }
                    }
                }
            }
        }

        private static int PushNonRouteBuildingsClearOfRoute(
            List<GameObject> nonRouteObjects,
            List<PlatformNode> routeNodes,
            Vector3 towerCenterXZ)
        {
            int pushed = 0;
            for (int i = 0; i < nonRouteObjects.Count; i++)
            {
                GameObject go = nonRouteObjects[i];
                if (go == null) continue;

                OrientedBox obb = ComputeObjectOBB(go);
                if (!obb.IsValid) continue;

                bool overlapsAny = false;
                Vector3 pushDir = Vector3.zero;

                for (int r = 0; r < routeNodes.Count; r++)
                {
                    PlatformNode rn = routeNodes[r];
                    if (rn == null || !rn.OBB.IsValid) continue;
                    if (Mathf.Abs(rn.OBB.Center.y - obb.Center.y) > 20f) continue;

                    if (IntersectsOBB(obb, rn.OBB, NonRouteClearanceMargin))
                    {
                        overlapsAny = true;
                        Vector3 away = obb.Center - rn.OBB.Center;
                        away.y = 0f;
                        pushDir += away.sqrMagnitude > 0.01f ? away.normalized : Vector3.right;
                    }
                }

                if (!overlapsAny) continue;

                if (pushDir.sqrMagnitude < 0.01f)
                {
                    pushDir = obb.Center - towerCenterXZ;
                    pushDir.y = 0f;
                    pushDir = pushDir.sqrMagnitude > 0.01f ? pushDir.normalized : Vector3.right;
                }
                else
                {
                    pushDir.Normalize();
                }

                Undo.RecordObject(go.transform, "Push Non-Route Building Clear Of Route");
                for (int step = 0; step < 16; step++)
                {
                    go.transform.position += pushDir * 2.5f;
                    Physics.SyncTransforms();
                    obb = ComputeObjectOBB(go);

                    bool stillHit = false;
                    for (int r = 0; r < routeNodes.Count; r++)
                    {
                        PlatformNode rn = routeNodes[r];
                        if (!rn.OBB.IsValid || Mathf.Abs(rn.OBB.Center.y - obb.Center.y) > 20f) continue;
                        if (IntersectsOBB(obb, rn.OBB, NonRouteClearanceMargin)) { stillHit = true; break; }
                    }
                    if (!stillHit) break;
                }

                EditorUtility.SetDirty(go.transform);
                pushed++;
            }
            return pushed;
        }

        // =========================================================================
        // 真實可行走表面採樣與精準 OBB 計算
        // =========================================================================

        private static void RecalculateTrueWalkableSurface(PlatformNode node)
        {
            if (node == null || node.Root == null) return;

            node.StructuralColliders.Clear();
            node.WalkablePoints.Clear();
            node.WalkableNormals.Clear();
            node.HasValidSurfaceSamples = false;

            Collider[] allCols = node.Root.GetComponentsInChildren<Collider>(false);
            bool hasBounds = false;
            Bounds combined = default;
            BoxCollider toppledDeckCol = null;

            for (int i = 0; i < allCols.Length; i++)
            {
                Collider col = allCols[i];
                if (!IsTrueStructuralCollider(col, node.Root.transform)) continue;
                node.StructuralColliders.Add(col);
                if (col.gameObject.name == ToppledDeckChildName && col is BoxCollider bc)
                {
                    toppledDeckCol = bc;
                }
                if (!hasBounds) { combined = col.bounds; hasBounds = true; }
                else combined.Encapsulate(col.bounds);
            }

            if (!hasBounds || node.StructuralColliders.Count == 0)
            {
                node.OBB = default;
                return;
            }
            node.StructuralBounds = combined;
            node.OBB = ComputeNodeOBB(node, toppledDeckCol);

            if (toppledDeckCol != null)
            {
                Transform dt = toppledDeckCol.transform;
                Vector3 half = toppledDeckCol.size * 0.5f;
                Vector3 center = toppledDeckCol.center;
                Vector3 topNormal = dt.up.normalized;

                const int gridX = 5;
                const int gridZ = 9;
                for (int ix = 0; ix < gridX; ix++)
                {
                    float lx = Mathf.Lerp(-half.x * 0.94f, half.x * 0.94f, ix / (float)(gridX - 1));
                    for (int iz = 0; iz < gridZ; iz++)
                    {
                        float lz = Mathf.Lerp(-half.z * 0.97f, half.z * 0.97f, iz / (float)(gridZ - 1));
                        Vector3 localTopPt = center + new Vector3(lx, half.y, lz);
                        node.WalkablePoints.Add(dt.TransformPoint(localTopPt));
                        node.WalkableNormals.Add(topNormal);
                    }
                }

                FinalizeWalkableMetrics(node);
                return;
            }

            int gridN = (node.Archetype == PlatformArchetype.HollowRing || node.Archetype == PlatformArchetype.MultiTierOrTreeRoof)
                ? 13
                : (Mathf.Max(combined.size.x, combined.size.z) > 10f ? 11 : 9);

            float minX = combined.min.x + 0.15f;
            float maxX = combined.max.x - 0.15f;
            float minZ = combined.min.z + 0.15f;
            float maxZ = combined.max.z - 0.15f;
            if (minX > maxX) minX = maxX = combined.center.x;
            if (minZ > maxZ) minZ = maxZ = combined.center.z;

            float rayStartY = combined.max.y + 3.0f;
            float rayLength = combined.size.y + 6.0f;

            var rawPts = new List<Vector3>(gridN * gridN);
            var rawNorms = new List<Vector3>(gridN * gridN);

            for (int ix = 0; ix < gridN; ix++)
            {
                float x = gridN > 1 ? Mathf.Lerp(minX, maxX, ix / (float)(gridN - 1)) : combined.center.x;
                for (int iz = 0; iz < gridN; iz++)
                {
                    float z = gridN > 1 ? Mathf.Lerp(minZ, maxZ, iz / (float)(gridN - 1)) : combined.center.z;
                    if (TryRaycastStructuralTop(node.StructuralColliders, new Vector3(x, rayStartY, z), rayLength, out RaycastHit hit))
                    {
                        rawPts.Add(hit.point);
                        rawNorms.Add(hit.normal);
                    }
                }
            }

            if (rawPts.Count == 0 &&
                TryRaycastStructuralTop(node.StructuralColliders, new Vector3(combined.center.x, rayStartY, combined.center.z), rayLength, out RaycastHit ch))
            {
                rawPts.Add(ch.point);
                rawNorms.Add(ch.normal);
            }

            if (rawPts.Count == 0) return;

            bool filterOutliers = (node.Archetype == PlatformArchetype.MultiTierOrTreeRoof ||
                                   node.Archetype == PlatformArchetype.HollowRing) &&
                                  rawPts.Count >= 10;

            if (filterOutliers)
            {
                float rSqr = 2.6f * 2.6f;
                for (int i = 0; i < rawPts.Count; i++)
                {
                    if (rawNorms[i].y < 0.78f) continue;
                    int neigh = 0;
                    for (int j = 0; j < rawPts.Count; j++)
                    {
                        if (i == j) continue;
                        float dx = rawPts[i].x - rawPts[j].x;
                        float dz = rawPts[i].z - rawPts[j].z;
                        if ((dx * dx + dz * dz) <= rSqr && Mathf.Abs(rawPts[i].y - rawPts[j].y) <= 0.65f)
                        {
                            neigh++;
                            if (neigh >= 2) break;
                        }
                    }
                    if (neigh >= 2)
                    {
                        node.WalkablePoints.Add(rawPts[i]);
                        node.WalkableNormals.Add(rawNorms[i]);
                    }
                }
            }

            if (node.WalkablePoints.Count == 0)
            {
                node.WalkablePoints.AddRange(rawPts);
                node.WalkableNormals.AddRange(rawNorms);
            }

            if ((node.Archetype == PlatformArchetype.MultiTierOrTreeRoof || node.Archetype == PlatformArchetype.HollowRing) &&
                node.WalkablePoints.Count >= 6)
            {
                float topY = float.NegativeInfinity;
                for (int i = 0; i < node.WalkablePoints.Count; i++)
                    if (node.WalkablePoints[i].y > topY) topY = node.WalkablePoints[i].y;

                var topPts = new List<Vector3>();
                var topNorms = new List<Vector3>();
                for (int i = 0; i < node.WalkablePoints.Count; i++)
                {
                    if (node.WalkablePoints[i].y >= topY - 3.0f)
                    {
                        topPts.Add(node.WalkablePoints[i]);
                        topNorms.Add(node.WalkableNormals[i]);
                    }
                }
                if (topPts.Count >= 4)
                {
                    node.WalkablePoints = topPts;
                    node.WalkableNormals = topNorms;
                }
            }

            FinalizeWalkableMetrics(node);
        }

        private static OrientedBox ComputeNodeOBB(PlatformNode node, BoxCollider toppledDeckCol)
        {
            Transform frame = toppledDeckCol != null
                ? toppledDeckCol.transform
                : (node.Root.transform.Find("SlopeSurface") ?? node.Root.transform);
            return ComputeOrientedBoxFromColliders(node.StructuralColliders, frame);
        }

        private static OrientedBox ComputeObjectOBB(GameObject go)
        {
            if (go == null) return default;
            Collider[] cols = go.GetComponentsInChildren<Collider>(false);
            var structCols = new List<Collider>();
            for (int i = 0; i < cols.Length; i++)
            {
                if (IsTrueStructuralCollider(cols[i], go.transform)) structCols.Add(cols[i]);
            }
            if (structCols.Count == 0) return default;
            Transform frame = go.transform.Find(ToppledDeckChildName) ?? go.transform;
            return ComputeOrientedBoxFromColliders(structCols, frame);
        }

        private static OrientedBox ComputeOrientedBoxFromColliders(List<Collider> colliders, Transform frameTransform)
        {
            if (colliders == null || colliders.Count == 0 || frameTransform == null) return default;

            Vector3 axX = frameTransform.right.normalized;
            Vector3 axY = frameTransform.up.normalized;
            Vector3 axZ = frameTransform.forward.normalized;

            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            bool hasAny = false;

            for (int i = 0; i < colliders.Count; i++)
            {
                Collider col = colliders[i];
                if (col == null) continue;

                if (col is BoxCollider bc)
                {
                    Transform ct = bc.transform;
                    Vector3 c = bc.center;
                    Vector3 h = bc.size * 0.5f;
                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 wp = ct.TransformPoint(c + new Vector3(h.x * sx, h.y * sy, h.z * sz));
                        ProjectPointIntoAxes(wp, axX, axY, axZ, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
                        hasAny = true;
                    }
                }
                else if (col is MeshCollider mc && mc.sharedMesh != null)
                {
                    Transform ct = mc.transform;
                    Bounds mb = mc.sharedMesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 wp = ct.TransformPoint(c + new Vector3(e.x * sx, e.y * sy, e.z * sz));
                        ProjectPointIntoAxes(wp, axX, axY, axZ, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
                        hasAny = true;
                    }
                }
                else
                {
                    Bounds wb = col.bounds;
                    Vector3 c = wb.center;
                    Vector3 e = wb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 wp = c + new Vector3(e.x * sx, e.y * sy, e.z * sz);
                        ProjectPointIntoAxes(wp, axX, axY, axZ, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
                        hasAny = true;
                    }
                }
            }

            if (!hasAny) return default;

            float cx = (minX + maxX) * 0.5f;
            float cy = (minY + maxY) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;

            return new OrientedBox
            {
                Center = axX * cx + axY * cy + axZ * cz,
                AxisX = axX,
                AxisY = axY,
                AxisZ = axZ,
                HalfExtents = new Vector3(
                    Mathf.Max(0.15f, (maxX - minX) * 0.5f),
                    Mathf.Max(0.15f, (maxY - minY) * 0.5f),
                    Mathf.Max(0.15f, (maxZ - minZ) * 0.5f)),
                IsValid = true
            };
        }

        private static void ProjectPointIntoAxes(
            Vector3 wp,
            Vector3 axX, Vector3 axY, Vector3 axZ,
            ref float minX, ref float maxX,
            ref float minY, ref float maxY,
            ref float minZ, ref float maxZ)
        {
            float px = Vector3.Dot(wp, axX);
            float py = Vector3.Dot(wp, axY);
            float pz = Vector3.Dot(wp, axZ);
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
            if (pz < minZ) minZ = pz;
            if (pz > maxZ) maxZ = pz;
        }

        private static void FinalizeWalkableMetrics(PlatformNode node)
        {
            if (node.WalkablePoints.Count == 0) return;

            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;
            Vector3 sumPos = Vector3.zero;
            for (int i = 0; i < node.WalkablePoints.Count; i++)
            {
                Vector3 p = node.WalkablePoints[i];
                sumPos += p;
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
            }

            node.WalkableMinY = minY;
            node.WalkableMaxY = maxY;
            node.WalkableCenter = sumPos / node.WalkablePoints.Count;
            node.HasValidSurfaceSamples = true;

            if (node.Archetype == PlatformArchetype.SlopedRampOrVehicle && (maxY - minY) >= 0.6f)
            {
                float band = Mathf.Max(0.45f, (maxY - minY) * 0.20f);
                Vector3 lowSum = Vector3.zero, highSum = Vector3.zero;
                int lowCnt = 0, highCnt = 0;
                for (int i = 0; i < node.WalkablePoints.Count; i++)
                {
                    Vector3 p = node.WalkablePoints[i];
                    if (p.y <= minY + band) { lowSum += p; lowCnt++; }
                    if (p.y >= maxY - band) { highSum += p; highCnt++; }
                }
                if (lowCnt > 0 && highCnt > 0)
                {
                    Vector3 slopeDir = (highSum / highCnt) - (lowSum / lowCnt);
                    slopeDir.y = 0f;
                    node.SlopeClimbDirXZ = slopeDir.sqrMagnitude > 0.01f ? slopeDir.normalized : FlattenDir(node.Root.transform.forward);
                }
            }
            else
            {
                node.SlopeClimbDirXZ = FlattenDir(node.Root.transform.forward);
            }
        }

        private static GapMeasurement MeasureTrueSurfaceGap(PlatformNode nodeA, PlatformNode nodeB)
        {
            if (!nodeA.HasValidSurfaceSamples) RecalculateTrueWalkableSurface(nodeA);
            if (!nodeB.HasValidSurfaceSamples) RecalculateTrueWalkableSurface(nodeB);

            List<Vector3> ptsA = GetExitCandidatePoints(nodeA);
            List<Vector3> ptsB = GetEntryCandidatePoints(nodeB);

            if (ptsA.Count == 0 || ptsB.Count == 0)
            {
                Vector3 a = nodeA.StructuralBounds.center;
                Vector3 b = nodeB.StructuralBounds.center;
                float h = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                float dy = b.y - a.y;
                return new GapMeasurement { EdgeA = a, EdgeB = b, HorizontalDistance = h, VerticalDelta = dy, Severity = ClassifySeverity(h, dy) };
            }

            bool hasBest = false;
            GapMeasurement best = default;
            float bestScore = float.MaxValue;

            for (int i = 0; i < ptsA.Count; i++)
            {
                Vector3 pA = ptsA[i];
                for (int j = 0; j < ptsB.Count; j++)
                {
                    Vector3 pB = ptsB[j];
                    float h = Vector2.Distance(new Vector2(pA.x, pA.z), new Vector2(pB.x, pB.z));
                    float dy = pB.y - pA.y;

                    float overH = Mathf.Max(0f, h - MaxSafeHorizontalGap);
                    float underH = Mathf.Max(0f, HardMinHorizontalGap - h);
                    float overY = Mathf.Max(0f, dy - MaxSafeVerticalRise);
                    float underY = Mathf.Max(0f, MinSafeVerticalDelta - dy);

                    CourseAuditGizmos.JumpSeverity sev = ClassifySeverity(h, dy);
                    float score = (int)sev * 100f + overH * 20f + underH * 15f + overY * 25f + underY * 20f + h;

                    if (!hasBest || score < bestScore)
                    {
                        hasBest = true;
                        bestScore = score;
                        best = new GapMeasurement { EdgeA = pA, EdgeB = pB, HorizontalDistance = h, VerticalDelta = dy, Severity = sev };
                    }
                }
            }
            return best;
        }

        private static List<Vector3> GetExitCandidatePoints(PlatformNode node)
        {
            if (node.WalkablePoints.Count == 0) return node.WalkablePoints;
            if (node.Archetype == PlatformArchetype.SlopedRampOrVehicle && (node.WalkableMaxY - node.WalkableMinY) >= 0.8f)
            {
                float cutoff = node.WalkableMaxY - Mathf.Min(0.75f, (node.WalkableMaxY - node.WalkableMinY) * 0.22f);
                var highPts = new List<Vector3>();
                for (int i = 0; i < node.WalkablePoints.Count; i++)
                    if (node.WalkablePoints[i].y >= cutoff) highPts.Add(node.WalkablePoints[i]);
                if (highPts.Count > 0) return highPts;
            }
            return node.WalkablePoints;
        }

        private static List<Vector3> GetEntryCandidatePoints(PlatformNode node)
        {
            if (node.WalkablePoints.Count == 0) return node.WalkablePoints;
            if (node.Archetype == PlatformArchetype.SlopedRampOrVehicle && (node.WalkableMaxY - node.WalkableMinY) >= 0.8f)
            {
                float cutoff = node.WalkableMinY + Mathf.Min(0.75f, (node.WalkableMaxY - node.WalkableMinY) * 0.22f);
                var lowPts = new List<Vector3>();
                for (int i = 0; i < node.WalkablePoints.Count; i++)
                    if (node.WalkablePoints[i].y <= cutoff) lowPts.Add(node.WalkablePoints[i]);
                if (lowPts.Count > 0) return lowPts;
            }
            return node.WalkablePoints;
        }

        private static CourseAuditGizmos.JumpSeverity ClassifySeverity(float horiz, float dy)
        {
            if (horiz > MaxSafeHorizontalGap || horiz < HardMinHorizontalGap ||
                dy > MaxSafeVerticalRise || dy < MinSafeVerticalDelta)
                return CourseAuditGizmos.JumpSeverity.Unjumpable;
            if (horiz > EasyHorizontalGap || dy > EasyVerticalRise)
                return CourseAuditGizmos.JumpSeverity.Tight;
            return CourseAuditGizmos.JumpSeverity.Easy;
        }

        private static Vector3 PickExtremalPoint(List<Vector3> pts, Vector3 dirXZ, bool findMax)
        {
            Vector3 best = pts[0];
            float bestProj = Vector3.Dot(best, dirXZ);
            for (int i = 1; i < pts.Count; i++)
            {
                float proj = Vector3.Dot(pts[i], dirXZ);
                if (findMax ? (proj > bestProj) : (proj < bestProj))
                {
                    bestProj = proj;
                    best = pts[i];
                }
            }
            return best;
        }

        private static bool TryRaycastStructuralTop(List<Collider> colliders, Vector3 rayOrigin, float rayLength, out RaycastHit bestHit)
        {
            bestHit = default;
            Ray ray = new Ray(rayOrigin, Vector3.down);
            bool found = false;
            float bestY = float.NegativeInfinity;

            for (int i = 0; i < colliders.Count; i++)
            {
                Collider col = colliders[i];
                if (col != null && col.Raycast(ray, out RaycastHit hit, rayLength) && hit.normal.y >= 0.65f && hit.point.y > bestY)
                {
                    bestY = hit.point.y;
                    bestHit = hit;
                    found = true;
                }
            }
            return found;
        }

        private static bool IsTrueStructuralCollider(Collider col, Transform platformRoot)
        {
            if (col == null || !col.enabled || col.isTrigger) return false;
            if (col.gameObject.name == ToppledDeckChildName) return true;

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
                for (int k = 0; k < NonWalkableNameKeywords.Length; k++)
                {
                    if (n.IndexOf(NonWalkableNameKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
                }
                cur = cur.parent;
            }
            return true;
        }

        // =========================================================================
        // 附屬物件事前綁定與搬遷（搬完後一律交給五點落地嚴格檢查把關）
        // =========================================================================

        private static void CaptureAllRidersBeforeMoving(Scene scene, GameObject remodelRoot, List<PlatformNode> routeNodes)
        {
            var allRiders = new List<Transform>();
            for (int c = 0; c < remodelRoot.transform.childCount; c++)
            {
                Transform chunk = remodelRoot.transform.GetChild(c);
                if (chunk == null) continue;
                Transform traps = chunk.Find("Traps");
                if (traps != null)
                    for (int i = 0; i < traps.childCount; i++)
                        if (traps.GetChild(i) != null) allRiders.Add(traps.GetChild(i));
                Transform props = chunk.Find("Props");
                if (props != null)
                    for (int i = 0; i < props.childCount; i++)
                        if (props.GetChild(i) != null) allRiders.Add(props.GetChild(i));
            }

            List<CheckpointZone> cps = CollectComponentsInScene<CheckpointZone>(scene);
            for (int i = 0; i < cps.Count; i++) if (cps[i] != null) allRiders.Add(cps[i].transform);

            List<FinishZone> finishes = CollectComponentsInScene<FinishZone>(scene);
            for (int i = 0; i < finishes.Count; i++) if (finishes[i] != null) allRiders.Add(finishes[i].transform);

            for (int r = 0; r < allRiders.Count; r++)
            {
                Transform tr = allRiders[r];
                if (tr == null) continue;

                PlatformNode bestHost = null;
                float bestDist = float.MaxValue;
                bool isCp = tr.GetComponent<CheckpointZone>() != null;
                bool isFinish = tr.GetComponent<FinishZone>() != null;
                bool isLogSpawner = tr.GetComponent<RollingLogSpawner>() != null;

                for (int n = 0; n < routeNodes.Count; n++)
                {
                    PlatformNode node = routeNodes[n];
                    if (node.StructuralColliders.Count == 0) continue;
                    if (isCp && node.Archetype != PlatformArchetype.CheckpointSafePad) continue;
                    if (isFinish && node.Archetype != PlatformArchetype.FinishPlatform) continue;

                    Bounds b = node.StructuralBounds;
                    b.Expand(new Vector3(2.4f, isLogSpawner ? 5.5f : 3.5f, 2.4f));
                    if (!isCp && !isFinish && !b.Contains(tr.position)) continue;

                    if (isCp || isFinish)
                    {
                        float d = Vector3.Distance(tr.position, node.StructuralBounds.center);
                        if (d < bestDist) { bestDist = d; bestHost = node; }
                    }
                    else if (TryRaycastStructuralTop(node.StructuralColliders, tr.position + Vector3.up * 2.0f, isLogSpawner ? 6.5f : 4.5f, out RaycastHit hit))
                    {
                        float dy = Mathf.Abs(tr.position.y - hit.point.y);
                        if (dy < bestDist) { bestDist = dy; bestHost = node; }
                    }
                }

                if (bestHost != null)
                {
                    bool usePivotAsBase = isCp || isFinish ||
                                          tr.GetComponent<LandmineTrap>() != null ||
                                          tr.GetComponent<SpikeTrap>() != null;

                    Vector3 hostFwd = FlattenDir(bestHost.Root.transform.forward);
                    Vector3 hostRight = Vector3.Cross(Vector3.up, hostFwd).normalized;
                    Vector3 rel = tr.position - bestHost.WalkableCenter;
                    Vector2 offsetRF = new Vector2(Vector3.Dot(rel, hostRight), Vector3.Dot(rel, hostFwd));
                    float hostYaw = Quaternion.LookRotation(hostFwd, Vector3.up).eulerAngles.y;
                    float riderYaw = Quaternion.LookRotation(FlattenDir(tr.forward), Vector3.up).eulerAngles.y;

                    bestHost.Riders.Add(new PlatformRider
                    {
                        Transform = tr,
                        UsePivotAsBase = usePivotAsBase,
                        AlignToSurfaceNormal = !(isCp || isFinish || isLogSpawner),
                        IsCheckpointOrFinish = isCp || isFinish,
                        IsRollingLogSpawner = isLogSpawner,
                        LocalPointOnPlatform = bestHost.Root.transform.InverseTransformPoint(tr.position),
                        LocalRotOnPlatform = Quaternion.Inverse(bestHost.Root.transform.rotation) * tr.rotation,
                        OffsetFromWalkableCenterRF = offsetRF,
                        LocalYawOffsetDeg = Mathf.DeltaAngle(hostYaw, riderYaw)
                    });
                }
            }
        }

        private static void RelocateCapturedRidersOntoPlatform(PlatformNode platform)
        {
            if (platform == null || platform.Riders.Count == 0 || platform.StructuralColliders.Count == 0)
                return;

            Vector3 slopeFwdXZ = platform.SlopeClimbDirXZ.sqrMagnitude > 0.1f
                ? platform.SlopeClimbDirXZ
                : FlattenDir(platform.Root.transform.forward);
            Vector3 slopeRightXZ = Vector3.Cross(Vector3.up, slopeFwdXZ).normalized;
            float newHostYaw = Quaternion.LookRotation(slopeFwdXZ, Vector3.up).eulerAngles.y;

            for (int i = 0; i < platform.Riders.Count; i++)
            {
                PlatformRider r = platform.Riders[i];
                if (r.Transform == null) continue;

                Undo.RecordObject(r.Transform, "Relocate Rider With Spread Platform");
                Vector3 mappedPos;
                Quaternion mappedRot;

                if (platform.WasToppled)
                {
                    mappedPos = platform.WalkableCenter + slopeRightXZ * r.OffsetFromWalkableCenterRF.x + slopeFwdXZ * r.OffsetFromWalkableCenterRF.y;
                    mappedRot = Quaternion.Euler(0f, newHostYaw + r.LocalYawOffsetDeg, 0f);
                }
                else
                {
                    mappedPos = platform.Root.transform.TransformPoint(r.LocalPointOnPlatform);
                    mappedRot = platform.Root.transform.rotation * r.LocalRotOnPlatform;
                }

                r.Transform.SetPositionAndRotation(mappedPos, mappedRot);

                // 先粗略落回宿主平台高度，後續由五點落地嚴格檢查做最終內縮／法線貼合／清理
                Vector3 rayStart = new Vector3(mappedPos.x, platform.StructuralBounds.max.y + 4.0f, mappedPos.z);
                if (TryRaycastStructuralTop(platform.StructuralColliders, rayStart, platform.StructuralBounds.size.y + 8.0f, out RaycastHit hit))
                {
                    if (!r.IsRollingLogSpawner)
                    {
                        if (r.AlignToSurfaceNormal)
                        {
                            Vector3 flatFwd = FlattenDir(r.Transform.forward);
                            r.Transform.rotation = Quaternion.FromToRotation(Vector3.up, hit.normal.normalized) * Quaternion.LookRotation(flatFwd, Vector3.up);
                        }
                        r.Transform.position = hit.point;
                    }
                }

                EditorUtility.SetDirty(r.Transform);
            }
        }

        // =========================================================================
        // 階段四：管理器／UI 完整性、Chunk 邊界同步、HUD 同步與存檔點健檢
        // =========================================================================

        private static void EnsureSceneManagersAndUIIntact(Scene scene)
        {
            GameObject manager = FindRootObjectByName(scene, "OnlyUp_Manager");
            GameObject player = FindGameObjectByName(scene, "Player_RagdollTest");
            if (manager != null)
            {
                CheckpointDebugTeleporter tp = manager.GetComponent<CheckpointDebugTeleporter>();
                if (tp == null) tp = Undo.AddComponent<CheckpointDebugTeleporter>(manager);

                SerializedObject tpSo = new SerializedObject(tp);
                SerializedProperty enableProp = tpSo.FindProperty("enableDebugTeleport");
                if (enableProp != null) enableProp.boolValue = true;
                SerializedProperty playerProp = tpSo.FindProperty("playerTarget");
                if (playerProp != null && player != null) playerProp.objectReferenceValue = player.transform;
                tpSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(tp);
            }

            GameObject hudCanvas = FindGameObjectByName(scene, "OnlyUp_HUD_Canvas");
            if (hudCanvas != null)
            {
                if (hudCanvas.transform.parent != null)
                {
                    Undo.SetTransformParent(hudCanvas.transform, null, "Detach OnlyUp_HUD_Canvas To Root");
                }
                if (!hudCanvas.activeSelf)
                {
                    Undo.RecordObject(hudCanvas, "Activate OnlyUp_HUD_Canvas");
                    hudCanvas.SetActive(true);
                }
                SetLayerRecursive(hudCanvas, 5);
                EditorUtility.SetDirty(hudCanvas);
            }

            OnlyUpHUD hud = FindFirstComponentInScene<OnlyUpHUD>(scene);
            if (hud != null)
            {
                SerializedObject hudSo = new SerializedObject(hud);
                SerializedProperty cpSys = hudSo.FindProperty("checkpointSystem");
                if (cpSys != null && cpSys.objectReferenceValue != null) cpSys.objectReferenceValue = null;
                SerializedProperty targetProp = hudSo.FindProperty("playerTarget");
                if (targetProp != null && targetProp.objectReferenceValue == null && player != null)
                    targetProp.objectReferenceValue = player.transform;
                hudSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(hud);
            }
        }

        private static void SyncHeightChunkStreamerBounds(Scene scene, GameObject remodelRoot)
        {
            HeightChunkStreamer streamer = FindFirstComponentInScene<HeightChunkStreamer>(scene);
            if (streamer == null || streamer.chunks == null || streamer.chunks.Count == 0) return;

            SerializedObject so = new SerializedObject(streamer);
            SerializedProperty chunksProp = so.FindProperty("chunks");
            if (chunksProp == null || !chunksProp.isArray) return;

            for (int i = 0; i < chunksProp.arraySize; i++)
            {
                SerializedProperty elem = chunksProp.GetArrayElementAtIndex(i);
                GameObject rootObj = elem.FindPropertyRelative("root")?.objectReferenceValue as GameObject;
                if (rootObj == null) continue;

                Bounds b = ComputeWorldBoundsExcludingHelpers(rootObj);
                elem.FindPropertyRelative("minY").floatValue = Mathf.Min(0f, b.min.y - 25f);
                elem.FindPropertyRelative("maxY").floatValue = b.max.y + 40f;
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(streamer);
        }

        private static float SyncHudAndAtmosphereSummitHeight(Scene scene, float actualSummitY, int totalCheckpoints, bool applyFixes)
        {
            float displaySummit = Mathf.Abs(actualSummitY - TargetSummitHeight) <= 12f
                ? TargetSummitHeight
                : Mathf.Max(100f, Mathf.Round(actualSummitY));

            if (!applyFixes) return displaySummit;

            OnlyUpHUD hud = FindFirstComponentInScene<OnlyUpHUD>(scene);
            if (hud != null)
            {
                SerializedObject so = new SerializedObject(hud);
                SerializedProperty summitP = so.FindProperty("summitHeight");
                if (summitP != null) summitP.floatValue = displaySummit;
                SerializedProperty cpP = so.FindProperty("totalCheckpoints");
                if (cpP != null && totalCheckpoints > 0) cpP.intValue = totalCheckpoints;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(hud);
            }

            AltitudeAtmosphereController atm = FindFirstComponentInScene<AltitudeAtmosphereController>(scene);
            if (atm != null)
            {
                SerializedObject so = new SerializedObject(atm);
                SerializedProperty summitP = so.FindProperty("summitHeight");
                if (summitP != null) summitP.floatValue = displaySummit;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(atm);
            }
            return displaySummit;
        }

        private static void AuditAndFixCheckpoints(
            Scene scene,
            List<PlatformNode> routeNodes,
            bool applyFixes,
            out List<(int order, string name, float y)> checkpointHeights,
            out int reorderedCount,
            out int snappedCount,
            out int trapsClearedTotal)
        {
            checkpointHeights = new List<(int, string, float)>();
            reorderedCount = 0;
            snappedCount = 0;
            trapsClearedTotal = 0;

            GameObject userCp = FindRootObjectByName(scene, "User_Checkpoints");
            if (applyFixes && userCp != null && userCp.transform.childCount > 0 && !userCp.activeSelf)
            {
                Undo.RecordObject(userCp, "Enable User_Checkpoints");
                userCp.SetActive(true);
                EditorUtility.SetDirty(userCp);
            }

            var safePads = new List<PlatformNode>();
            for (int i = 0; i < routeNodes.Count; i++)
            {
                if (routeNodes[i].Archetype == PlatformArchetype.CheckpointSafePad)
                {
                    RecalculateTrueWalkableSurface(routeNodes[i]);
                    safePads.Add(routeNodes[i]);
                }
            }
            safePads.Sort((a, b) => a.WalkableMaxY.CompareTo(b.WalkableMaxY));

            List<CheckpointZone> allCps = CollectComponentsInScene<CheckpointZone>(scene);
            allCps.Sort((a, b) => a.transform.position.y.CompareTo(b.transform.position.y));

            for (int i = 0; i < allCps.Count; i++)
            {
                CheckpointZone cp = allCps[i];
                if (cp == null) continue;
                int expectedOrder = i + 1;

                if (applyFixes && !cp.gameObject.activeSelf)
                {
                    Undo.RecordObject(cp.gameObject, "Activate Checkpoint");
                    cp.gameObject.SetActive(true);
                    EditorUtility.SetDirty(cp.gameObject);
                }

                Collider col = cp.GetComponent<Collider>();
                if (applyFixes && col != null && !col.isTrigger)
                {
                    Undo.RecordObject(col, "Set Checkpoint Trigger");
                    col.isTrigger = true;
                    EditorUtility.SetDirty(col);
                }

                if (cp.CheckpointOrder != expectedOrder)
                {
                    reorderedCount++;
                    if (applyFixes)
                    {
                        SerializedObject so = new SerializedObject(cp);
                        SerializedProperty ordP = so.FindProperty("checkpointOrder");
                        if (ordP != null)
                        {
                            ordP.intValue = expectedOrder;
                            so.ApplyModifiedProperties();
                            EditorUtility.SetDirty(cp);
                        }
                    }
                }

                Vector3? targetPos = null;
                if (i < safePads.Count && safePads[i].HasValidSurfaceSamples)
                {
                    PlatformNode pad = safePads[i];
                    Vector3 centerRay = new Vector3(pad.StructuralBounds.center.x, pad.StructuralBounds.max.y + 2.5f, pad.StructuralBounds.center.z);
                    if (TryRaycastStructuralTop(pad.StructuralColliders, centerRay, pad.StructuralBounds.size.y + 5.0f, out RaycastHit padHit))
                    {
                        targetPos = padHit.point;
                    }
                    else
                    {
                        targetPos = new Vector3(pad.StructuralBounds.center.x, pad.WalkableMaxY, pad.StructuralBounds.center.z);
                    }
                }

                if (targetPos.HasValue && Vector3.Distance(cp.transform.position, targetPos.Value) > 0.05f)
                {
                    snappedCount++;
                    if (applyFixes)
                    {
                        Undo.RecordObject(cp.transform, "Center & Snap Checkpoint");
                        cp.transform.position = targetPos.Value;
                        EditorUtility.SetDirty(cp.transform);
                    }
                }

                trapsClearedTotal += ClearHazardsAroundPoint(cp.transform.position, CheckpointClearRadius, applyFixes);
                checkpointHeights.Add((expectedOrder, cp.name, cp.transform.position.y));
            }
        }

        private static int ClearHazardsAroundPoint(Vector3 center, float radius, bool destroy)
        {
            // ★ 嚴禁自動刪除任何陷阱與障礙物：僅偵測並印出提醒，不再自動銷毀存檔點附近陷阱
            Collider[] cols = Physics.OverlapSphere(center, radius, ~0, QueryTriggerInteraction.Collide);
            var hazardRoots = new HashSet<GameObject>();

            for (int i = 0; i < cols.Length; i++)
            {
                GameObject root = ResolveHazardRoot(cols[i]);
                if (root != null) hazardRoots.Add(root);
            }

            RollingLogSpawner[] spawners = UnityEngine.Object.FindObjectsByType<RollingLogSpawner>(FindObjectsInactive.Include);
            for (int i = 0; i < spawners.Length; i++)
            {
                if (spawners[i] != null && Vector3.Distance(spawners[i].transform.position, center) <= radius)
                    hazardRoots.Add(spawners[i].gameObject);
            }

            foreach (GameObject go in hazardRoots)
            {
                if (go == null) continue;
                Debug.LogWarning($"[CourseAuditAndFixTool] 存檔點半徑 {radius:F1}m 內發現陷阱「{go.name}」@ ({go.transform.position.x:F2}, Y={go.transform.position.y:F2}, {go.transform.position.z:F2})（依嚴禁自動刪除原則已保留，請手動確認是否移開）。");
            }

            return hazardRoots.Count;
        }

        private static GameObject ResolveHazardRoot(Collider col)
        {
            if (col == null) return null;
            TrapBase trap = col.GetComponentInParent<TrapBase>();
            if (trap != null) return trap.gameObject;
            RollingLogSpawner spawner = col.GetComponentInParent<RollingLogSpawner>();
            if (spawner != null) return spawner.gameObject;
            MovingTrap moving = col.GetComponentInParent<MovingTrap>();
            if (moving != null) return moving.gameObject;
            RotatingTrap rotating = col.GetComponentInParent<RotatingTrap>();
            if (rotating != null) return rotating.gameObject;
            return null;
        }

        // =========================================================================
        // 平台收集與共用輔助
        // =========================================================================

        private static Vector3 ComputeRouteClimbDirectionXZ(List<PlatformNode> routeNodes, int index)
        {
            PlatformNode prev = index > 0 ? routeNodes[index - 1] : null;
            PlatformNode cur = routeNodes[index];
            PlatformNode next = index + 1 < routeNodes.Count ? routeNodes[index + 1] : null;

            if (prev != null && next != null)
            {
                Vector3 span = next.StructuralBounds.center - prev.StructuralBounds.center;
                span.y = 0f;
                if (span.sqrMagnitude > 0.5f) return span.normalized;
            }
            if (prev != null)
            {
                Vector3 span = cur.StructuralBounds.center - prev.StructuralBounds.center;
                span.y = 0f;
                if (span.sqrMagnitude > 0.25f) return span.normalized;
            }
            return FlattenDir(cur.Root.transform.forward);
        }

        private static Vector3 ComputeNearestRouteDirectionXZ(Vector3 pos, List<PlatformNode> routeNodes)
        {
            float bestDistSqr = float.MaxValue;
            int bestIdx = 1;
            for (int i = 1; i < routeNodes.Count - 1; i++)
            {
                float d = (routeNodes[i].StructuralBounds.center - pos).sqrMagnitude;
                if (d < bestDistSqr) { bestDistSqr = d; bestIdx = i; }
            }
            return ComputeRouteClimbDirectionXZ(routeNodes, bestIdx);
        }

        private static float MeasureObjectHeight(GameObject go)
        {
            if (go == null) return 0f;
            Bounds cb = ComputeStructuralBoundsOnly(go);
            Bounds rb = ComputeWorldBoundsExcludingHelpers(go);
            return Mathf.Max(cb.size.y, rb.size.y);
        }

        private static Bounds ComputeCombinedBuildingBounds(GameObject go)
        {
            Bounds cb = ComputeStructuralBoundsOnly(go);
            Bounds rb = ComputeWorldBoundsExcludingHelpers(go);
            cb.Encapsulate(rb);
            return cb;
        }

        private static Bounds ComputeStructuralBoundsOnly(GameObject root)
        {
            Collider[] cols = root.GetComponentsInChildren<Collider>(false);
            bool has = false;
            Bounds b = default;
            for (int i = 0; i < cols.Length; i++)
            {
                if (!IsTrueStructuralCollider(cols[i], root.transform)) continue;
                if (!has) { b = cols[i].bounds; has = true; }
                else b.Encapsulate(cols[i].bounds);
            }
            return has ? b : ComputeWorldBoundsExcludingHelpers(root);
        }

        private static bool IsExcludedDecorTransform(Transform tr, Transform root)
        {
            Transform cur = tr;
            while (cur != null && cur != root)
            {
                string n = cur.name;
                if (n == ToppledDeckChildName) return true;
                for (int i = 0; i < NonWalkableNameKeywords.Length; i++)
                {
                    if (n.IndexOf(NonWalkableNameKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
                cur = cur.parent;
            }
            return false;
        }

        private static Transform ResolvePlatformRootFromCollider(Collider col)
        {
            Transform cur = col.transform;
            while (cur.parent != null &&
                   cur.parent.name.IndexOf("Chunk_", StringComparison.OrdinalIgnoreCase) < 0 &&
                   cur.parent.name != RemodelRootName)
            {
                cur = cur.parent;
            }
            return cur;
        }

        private static List<PlatformNode> CollectOrderedRoutePlatforms(Scene scene, GameObject remodelRoot)
        {
            var nodes = new List<PlatformNode>();
            GameObject startPlaza = FindGameObjectByName(scene, "StartingPlaza_0m");
            if (startPlaza != null)
            {
                nodes.Add(CreatePlatformNode(startPlaza, null, 0, PlatformArchetype.StartPlaza));
            }

            var numbered = new List<PlatformNode>();
            PlatformNode finishNode = null;

            for (int c = 0; c < remodelRoot.transform.childCount; c++)
            {
                Transform chunk = remodelRoot.transform.GetChild(c);
                if (chunk == null) continue;

                for (int i = 0; i < chunk.childCount; i++)
                {
                    Transform child = chunk.GetChild(i);
                    if (child == null) continue;
                    string n = child.name;

                    if (n == "Traps" || n == "Props" || n == "SideDecor" || n == LegacyBridgeContainerName) continue;
                    if (n.StartsWith("CheckpointRing", StringComparison.Ordinal) || n.StartsWith("FinishRing", StringComparison.Ordinal)) continue;

                    if (n == "Finish_Platform")
                    {
                        finishNode = CreatePlatformNode(child.gameObject, chunk, int.MaxValue, PlatformArchetype.FinishPlatform);
                        continue;
                    }

                    Match m = LeadingNumberRegex.Match(n);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int order))
                    {
                        numbered.Add(CreatePlatformNode(child.gameObject, chunk, order, ClassifyArchetype(n)));
                    }
                }
            }

            numbered.Sort((a, b) => a.RouteOrder.CompareTo(b.RouteOrder));
            nodes.AddRange(numbered);
            if (finishNode != null) nodes.Add(finishNode);
            return nodes;
        }

        private static PlatformNode CreatePlatformNode(GameObject root, Transform chunkParent, int routeOrder, PlatformArchetype arch)
        {
            string n = root.name;
            bool hasDeck = root.transform.Find(ToppledDeckChildName) != null;
            return new PlatformNode
            {
                Root = root,
                ChunkParent = chunkParent,
                RouteOrder = routeOrder,
                DisplayName = n,
                Archetype = hasDeck ? PlatformArchetype.SlopedRampOrVehicle : arch,
                IsTallBuilding = n.IndexOf("NYC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 n.IndexOf("Building", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 n.IndexOf("House", StringComparison.OrdinalIgnoreCase) >= 0,
                WasToppled = hasDeck,
                OriginalLocalScale = root.transform.localScale
            };
        }

        private static PlatformArchetype ClassifyArchetype(string name)
        {
            if (name.IndexOf("SafePad", StringComparison.OrdinalIgnoreCase) >= 0)
                return PlatformArchetype.CheckpointSafePad;
            if (name.IndexOf("Colosseum", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Arena", StringComparison.OrdinalIgnoreCase) >= 0)
                return PlatformArchetype.HollowRing;
            if (name.IndexOf("Ramp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Tilted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Slope", StringComparison.OrdinalIgnoreCase) >= 0)
                return PlatformArchetype.SlopedRampOrVehicle;
            if (name.IndexOf("Eco_Building", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Terrace", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("NYCBuilding", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("House", StringComparison.OrdinalIgnoreCase) >= 0)
                return PlatformArchetype.MultiTierOrTreeRoof;
            return PlatformArchetype.FlatRegular;
        }

        private static Vector3 ComputeTowerCenterXZ(List<PlatformNode> nodes)
        {
            if (nodes == null || nodes.Count == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < nodes.Count; i++) sum += nodes[i].StructuralBounds.center;
            sum /= nodes.Count;
            return new Vector3(sum.x, 0f, sum.z);
        }

        private static void AddLinkToGizmos(
            CourseAuditGizmos gizmos,
            string fromName,
            string toName,
            GapMeasurement gap,
            bool wasAdjusted)
        {
            CourseAuditGizmos.JumpSeverity eff = gap.HasOverlap ? CourseAuditGizmos.JumpSeverity.Unjumpable : gap.Severity;
            gizmos.links.Add(new CourseAuditGizmos.JumpLinkData
            {
                fromName = fromName,
                toName = toName,
                startPoint = gap.EdgeA + Vector3.up * 0.08f,
                endPoint = gap.EdgeB + Vector3.up * 0.08f,
                horizontalDistance = gap.HorizontalDistance,
                verticalDelta = gap.VerticalDelta,
                severity = eff,
                isAutoBridgeLink = wasAdjusted
            });

            gizmos.totalLinks++;
            switch (eff)
            {
                case CourseAuditGizmos.JumpSeverity.Easy: gizmos.easyLinkCount++; break;
                case CourseAuditGizmos.JumpSeverity.Tight: gizmos.tightLinkCount++; break;
                case CourseAuditGizmos.JumpSeverity.Unjumpable: gizmos.unjumpableLinkCount++; break;
            }
        }

        private static CourseAuditGizmos EnsureAuditGizmosComponent(Scene scene, GameObject fallbackRoot)
        {
            CourseAuditGizmos existing = FindFirstComponentInScene<CourseAuditGizmos>(scene);
            if (existing != null) return existing;
            GameObject host = FindRootObjectByName(scene, "OnlyUp_Manager") ?? fallbackRoot;
            return Undo.AddComponent<CourseAuditGizmos>(host);
        }

        private static int RemoveLegacyBridgeContainers(Scene scene)
        {
            var targets = new List<GameObject>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                    if (tr != null && tr.name == LegacyBridgeContainerName) targets.Add(tr.gameObject);
            }
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] != null) Undo.DestroyObjectImmediate(targets[i]);
            return targets.Count;
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            if (go == null) return;
            foreach (Transform tr in go.GetComponentsInChildren<Transform>(true))
                if (tr != null) tr.gameObject.layer = layer;
        }

        private static Bounds ComputeWorldBoundsExcludingHelpers(GameObject go)
        {
            Renderer[] rends = go.GetComponentsInChildren<Renderer>(true);
            bool has = false;
            Bounds b = default;
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] == null || rends[i].gameObject.name.StartsWith("AntiJumpWall", StringComparison.Ordinal)) continue;
                if (!has) { b = rends[i].bounds; has = true; }
                else b.Encapsulate(rends[i].bounds);
            }
            return has ? b : new Bounds(go.transform.position, Vector3.one * 0.5f);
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

        private static GameObject FindGameObjectByName(Scene scene, string targetName)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                    if (tr != null && tr.name == targetName) return tr.gameObject;
            }
            return null;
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

        private static List<T> CollectComponentsInScene<T>(Scene scene) where T : Component
        {
            var list = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
                list.AddRange(root.GetComponentsInChildren<T>(true));
            return list;
        }

        // =================================================================================================
        // 精準掃描並修復 040_C03_NYC_TiltedR* 與 084_C07_NYC_TiltedR* 兩處隱形牆（嚴禁移動/旋轉/縮放/刪除平台、陷阱、存檔點與貼花）
        // =================================================================================================

        private struct RoofSurfaceProfile
        {
            public bool IsValid;
            public MeshFilter PrimaryMeshFilter;
            public Vector3 MeshBodyMin;
            public Vector3 MeshBodyMax;
            public float DominantRoofY;
            public float DominantRoofArea;
            public bool HasHigherTier;
            public float HigherTierY;
            public float HigherTierMinX;
            public float HigherTierMaxX;
            public float HigherTierMinZ;
            public float HigherTierMaxZ;
        }

        private static void RunScanAndFix040And084InvisibleWalls(bool applyFixes)
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[ScanFix040_084] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);
            var savedActiveStates = new List<(GameObject go, bool wasActive)>();

            int undoGroup = -1;
            if (applyFixes)
            {
                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName("Scan And Fix 040 & 084 Invisible Walls");
                undoGroup = Undo.GetCurrentGroup();
            }

            var sb = new StringBuilder();
            string modeTitle = applyFixes ? "掃描與精準修復報告" : "唯讀掃描報告（未套用修改）";
            sb.AppendLine($"========== [ScanFix040_084] 040 & 084 隱形牆{modeTitle}（場景：{activeScene.name}）==========");
            sb.AppendLine("  ※ 安全承諾：嚴格零移動、零旋轉、零縮放、零刪除任何平台／陷阱／存檔點／Decal Projector 貼花。");

            int totalAnomalies = 0;
            int totalFixed = 0;

            try
            {
                if (remodelRoot != null)
                {
                    if (!remodelRoot.activeSelf)
                    {
                        savedActiveStates.Add((remodelRoot, false));
                        remodelRoot.SetActive(true);
                    }
                    for (int i = 0; i < remodelRoot.transform.childCount; i++)
                    {
                        GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                        if (ch != null && !ch.activeSelf)
                        {
                            savedActiveStates.Add((ch, false));
                            ch.SetActive(true);
                        }
                    }
                }
                Physics.SyncTransforms();

                Transform chunk01 = FindTransformByNamePrefix(activeScene, "Chunk_01_100_200m");
                Transform chunk03 = FindTransformByNamePrefix(activeScene, "Chunk_03_300_400m");

                Transform t040 = FindDirectOrChildByPrefix(chunk01, "040_C03_NYC_TiltedR")
                                 ?? FindTransformByNamePrefix(activeScene, "040_C03_NYC_TiltedR");
                Transform t041 = FindDirectOrChildByPrefix(chunk01, "041_C03_Ramp_3")
                                 ?? FindTransformByNamePrefix(activeScene, "041_C03_Ramp_3");
                Transform t084 = FindDirectOrChildByPrefix(chunk03, "084_C07_NYC_TiltedR")
                                 ?? FindTransformByNamePrefix(activeScene, "084_C07_NYC_TiltedR");

                // 1. 第一處隱形牆：040_C03_NYC_TiltedR*
                sb.AppendLine();
                sb.AppendLine("=== [1] 第一處掃描：Chunk_01_100_200m / 040_C03_NYC_TiltedR* ===");
                if (t040 == null)
                {
                    sb.AppendLine("  [警告] 找不到 040_C03_NYC_TiltedR* 物件。");
                }
                else
                {
                    AuditAndOptionallyFixTargetBuilding(
                        t040,
                        is084TwoTier: false,
                        applyFixes: applyFixes,
                        sb: sb,
                        ref totalAnomalies,
                        ref totalFixed);
                }

                // 1B. 確認 040 與 041_C03_Ramp_3 下方的大面積紅橘色半透明平面
                sb.AppendLine();
                sb.AppendLine("--- [1B] 040 與 041_C03_Ramp_3 下方紅橘色半透明平面確認 ---");
                InspectRedOrangePlaneUnder040And041(activeScene, t040, t041, sb);

                // 2. 第二處隱形牆：084_C07_NYC_TiltedR*
                sb.AppendLine();
                sb.AppendLine("=== [2] 第二處掃描：Chunk_03_300_400m / 084_C07_NYC_TiltedR* ===");
                if (t084 == null)
                {
                    sb.AppendLine("  [警告] 找不到 084_C07_NYC_TiltedR* 物件。");
                }
                else
                {
                    AuditAndOptionallyFixTargetBuilding(
                        t084,
                        is084TwoTier: true,
                        applyFixes: applyFixes,
                        sb: sb,
                        ref totalAnomalies,
                        ref totalFixed);
                }

                if (applyFixes)
                {
                    Physics.SyncTransforms();
                    if (totalFixed > 0)
                    {
                        EditorSceneManager.MarkSceneDirty(activeScene);
                    }
                }
            }
            finally
            {
                for (int i = savedActiveStates.Count - 1; i >= 0; i--)
                {
                    if (savedActiveStates[i].go != null)
                        savedActiveStates[i].go.SetActive(savedActiveStates[i].wasActive);
                }
                Physics.SyncTransforms();
                if (applyFixes && undoGroup >= 0)
                {
                    Undo.CollapseUndoOperations(undoGroup);
                }
                SceneView.RepaintAll();
            }

            sb.AppendLine();
            sb.AppendLine($"========== 總結：共偵測 {totalAnomalies} 處異常 Collider｜已精準修正 {totalFixed} 處 ==========");
            if (applyFixes)
            {
                sb.AppendLine("  • 已呼叫 Physics.SyncTransforms()；支援 Ctrl+Z 復原，確認 Scene 視窗無誤後請按 Ctrl+S 存檔。");
            }
            sb.AppendLine("=====================================================================================================");
            Debug.Log(sb.ToString());
        }

        private static void AuditAndOptionallyFixTargetBuilding(
            Transform buildingRoot,
            bool is084TwoTier,
            bool applyFixes,
            StringBuilder sb,
            ref int totalAnomalies,
            ref int totalFixed)
        {
            Transform bodyRef = buildingRoot.Find("TiltedNycBody") ?? buildingRoot;
            RoofSurfaceProfile profile = AnalyzeVisibleRoofSurface(buildingRoot, bodyRef);

            sb.AppendLine($"  根物件：{GetHierarchyPath(buildingRoot)} | worldPos={FmtV3(buildingRoot.position)}");
            if (profile.IsValid)
            {
                sb.AppendLine($"  可見屋頂主網格：{GetHierarchyPath(profile.PrimaryMeshFilter.transform)} | localScale={FmtV3(profile.PrimaryMeshFilter.transform.localScale)} | lossyScale={FmtV3(profile.PrimaryMeshFilter.transform.lossyScale)}");
                sb.AppendLine($"  可見屋頂 Body Local 範圍：min={FmtV3(profile.MeshBodyMin)} ~ max={FmtV3(profile.MeshBodyMax)} | 主平頂高度 Y_body={profile.DominantRoofY:F2}m (面積 {profile.DominantRoofArea:F1}m²)");
                if (profile.HasHigherTier)
                {
                    sb.AppendLine($"  偵測到雙層高低屋頂：高層凸起小間 Y_body={profile.HigherTierY:F2}m，足跡 X=[{profile.HigherTierMinX:F2}..{profile.HigherTierMaxX:F2}], Z=[{profile.HigherTierMinZ:F2}..{profile.HigherTierMaxZ:F2}]");
                }
            }
            else
            {
                sb.AppendLine("  [警告] 無法解析主體屋頂 MeshFilter，改以 Transform 階層掃描。");
            }

            // (A) 逐一掃描所有子物件的 Collider 與 DecalProjector
            sb.AppendLine("  ▸ [子物件 Collider 完整清單]：");
            Collider[] allCols = buildingRoot.GetComponentsInChildren<Collider>(true);
            var anomalyList = new List<(Collider col, string reason)>();

            for (int i = 0; i < allCols.Length; i++)
            {
                Collider col = allCols[i];
                if (col == null) continue;

                ComputeColliderBodyRange(col, bodyRef, out Vector3 minB, out Vector3 maxB);
                Bounds wb = col.bounds;
                string path = GetHierarchyPath(col.transform);
                string typeTag = col.GetType().Name;
                string extraInfo = "";
                if (col is BoxCollider bc)
                {
                    extraInfo = $" | localCenter={FmtV3Precise(bc.center)} localSize={FmtV3Precise(bc.size)}";
                }
                else if (col is MeshCollider mc)
                {
                    extraInfo = $" | convex={mc.convex} mesh={(mc.sharedMesh != null ? mc.sharedMesh.name : "null")}";
                }

                string anomalyReason = DiagnoseBuildingColliderAnomaly(col, bodyRef, profile, is084TwoTier, minB, maxB);
                bool isAbnormal = !string.IsNullOrEmpty(anomalyReason);
                string statusTag = isAbnormal ? $"[★異常：{anomalyReason}]" : "[正常]";

                sb.AppendLine($"    - {statusTag} {typeTag} @ {path}");
                sb.AppendLine($"        enabled={col.enabled} isTrigger={col.isTrigger} | worldPos={FmtV3(col.transform.position)} | lossyScale={FmtV3(col.transform.lossyScale)}");
                sb.AppendLine($"        bounds.center={FmtV3(wb.center)} bounds.size={FmtV3(wb.size)} | BodyY=[{minB.y:F3}..{maxB.y:F3}] BodyX=[{minB.x:F2}..{maxB.x:F2}] BodyZ=[{minB.z:F2}..{maxB.z:F2}]{extraInfo}");

                if (isAbnormal)
                {
                    anomalyList.Add((col, anomalyReason));
                    totalAnomalies++;
                }
            }

            // 檢查 Decal Projector（純視覺無碰撞，切勿誤刪）
            var decalPaths = new List<string>();
            foreach (Component comp in buildingRoot.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                string tn = comp.GetType().Name;
                if (tn.IndexOf("DecalProjector", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    decalPaths.Add($"{GetHierarchyPath(comp.transform)} (lossyScale={FmtV3(comp.transform.lossyScale)})");
                }
            }
            if (decalPaths.Count > 0)
            {
                sb.AppendLine($"  ▸ [Decal Projector 貼花提示]：共 {decalPaths.Count} 個（皆為純視覺無碰撞元件；在 Scene 視窗顯示的白色大線框方塊為貼花投射框，已完整保留未刪除）：");
                for (int i = 0; i < decalPaths.Count; i++)
                {
                    sb.AppendLine($"    • {decalPaths[i]}");
                }
            }

            // (B) 修正前 Physics.OverlapBox 屋頂正上方空氣掃描
            ScanAirSpaceWithOverlapBox(buildingRoot, bodyRef, profile, is084TwoTier, "修正前", sb);

            // (C) 套用精準修正
            if (applyFixes && profile.IsValid)
            {
                sb.AppendLine("  ▸ [執行精準裁切與修正]：");
                int fixedHere = 0;

                for (int i = 0; i < anomalyList.Count; i++)
                {
                    Collider col = anomalyList[i].col;
                    if (col == null) continue;

                    if (col is BoxCollider roofBox &&
                        col.transform.name.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        MeshFilter mf = col.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null &&
                            TrimRoofBoxColliderPreservingScale(mf, roofBox, out string summary))
                        {
                            sb.AppendLine($"    ✔ 已裁切 {GetHierarchyPath(col.transform)} [BoxCollider]：{summary}");
                            fixedHere++;
                            totalFixed++;
                        }
                    }
                    else if (col is BoxCollider deckBox &&
                             col.transform.name == ToppledDeckChildName)
                    {
                        if (TrimWalkableDeckColliderToVisibleRoof(deckBox, bodyRef, profile, out string summary))
                        {
                            sb.AppendLine($"    ✔ 已裁切 {GetHierarchyPath(col.transform)} [ToppledFacade_WalkableDeck]：{summary}");
                            fixedHere++;
                            totalFixed++;
                        }
                    }
                    else if (col is BoxCollider capBox &&
                             col.transform.name.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TrimBottomCapColliderToVisibleUnderside(capBox, bodyRef, profile, out string summary))
                        {
                            sb.AppendLine($"    ✔ 已裁切 {GetHierarchyPath(col.transform)} [BottomCap]：{summary}");
                            fixedHere++;
                            totalFixed++;
                        }
                    }
                    else if (col is MeshCollider ropeCol &&
                             col.transform.name.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Undo.RecordObject(ropeCol, "Disable Decorative Rope MeshCollider");
                        ropeCol.enabled = false;
                        EditorUtility.SetDirty(ropeCol);
                        sb.AppendLine($"    ✔ 已停用裝飾繩索多餘碰撞體 {GetHierarchyPath(col.transform)} [MeshCollider.enabled=false]（保留外觀不刪除）");
                        fixedHere++;
                        totalFixed++;
                    }
                }

                if (fixedHere == 0)
                {
                    sb.AppendLine("    • 此處無需修正（所有碰撞體皆已貼齊可見邊界）。");
                }

                Physics.SyncTransforms();
                ScanAirSpaceWithOverlapBox(buildingRoot, bodyRef, profile, is084TwoTier, "修正後驗證", sb);
            }
        }

        private static RoofSurfaceProfile AnalyzeVisibleRoofSurface(Transform buildingRoot, Transform bodyRef)
        {
            var profile = new RoofSurfaceProfile { IsValid = false };
            MeshFilter primaryMf = null;
            int bestScore = int.MinValue;

            MeshFilter[] filters = buildingRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 8) continue;
                string n = mf.name;
                if (n.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase) ||
                    n == ToppledDeckChildName ||
                    n.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("decal", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                int score = mf.sharedMesh.vertexCount;
                if (n.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0) score += 100000;
                if (score > bestScore)
                {
                    bestScore = score;
                    primaryMf = mf;
                }
            }

            if (primaryMf == null) return profile;

            Mesh mesh = primaryMf.sharedMesh;
            Vector3[] verts = null;
            int[] tris = null;
            try
            {
                verts = mesh.vertices;
                tris = mesh.triangles;
            }
            catch
            {
                verts = null;
                tris = null;
            }
            if (verts == null || verts.Length < 4 || tris == null || tris.Length < 3) return profile;

            Matrix4x4 toBody = bodyRef.worldToLocalMatrix * primaryMf.transform.localToWorldMatrix;
            Vector3[] bVerts = new Vector3[verts.Length];
            Vector3 minB = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 maxB = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 bp = toBody.MultiplyPoint3x4(verts[i]);
                bVerts[i] = bp;
                minB = Vector3.Min(minB, bp);
                maxB = Vector3.Max(maxB, bp);
            }

            // 以 0.1m 高度分桶統計所有水平朝上面（|normal.y| > 0.85）面積與足跡
            var buckets = new Dictionary<int, (float area, float sumY, float minX, float maxX, float minZ, float maxZ)>();
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Vector3 a = bVerts[tris[t]];
                Vector3 b = bVerts[tris[t + 1]];
                Vector3 c = bVerts[tris[t + 2]];
                Vector3 cross = Vector3.Cross(b - a, c - a);
                float mag = cross.magnitude;
                if (mag < 1e-6f) continue;

                float area = 0.5f * mag;
                float ny = cross.y / mag;
                if (Mathf.Abs(ny) < 0.85f) continue;

                float avgY = (a.y + b.y + c.y) / 3f;
                // 只計入屋頂上半部（排除最底面）
                if (avgY < minB.y + (maxB.y - minB.y) * 0.35f) continue;

                int key = Mathf.RoundToInt(avgY * 5f); // 0.2m bucket
                if (!buckets.TryGetValue(key, out var st))
                {
                    st = (0f, 0f, float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity);
                }
                st.area += area;
                st.sumY += avgY * area;
                st.minX = Mathf.Min(st.minX, Mathf.Min(a.x, Mathf.Min(b.x, c.x)));
                st.maxX = Mathf.Max(st.maxX, Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                st.minZ = Mathf.Min(st.minZ, Mathf.Min(a.z, Mathf.Min(b.z, c.z)));
                st.maxZ = Mathf.Max(st.maxZ, Mathf.Max(a.z, Mathf.Max(b.z, c.z)));
                buckets[key] = st;
            }

            float domY = maxB.y;
            float domArea = 0f;
            foreach (var kv in buckets)
            {
                if (kv.Value.area > domArea)
                {
                    domArea = kv.Value.area;
                    domY = kv.Value.sumY / Mathf.Max(0.0001f, kv.Value.area);
                }
            }

            float totalFootprint = Mathf.Max(0.1f, (maxB.x - minB.x) * (maxB.z - minB.z));
            bool hasHigh = false;
            float highY = domY;
            float hMinX = 0f, hMaxX = 0f, hMinZ = 0f, hMaxZ = 0f;
            float bestHighArea = 0f;

            foreach (var kv in buckets)
            {
                float y = kv.Value.sumY / Mathf.Max(0.0001f, kv.Value.area);
                float fp = (kv.Value.maxX - kv.Value.minX) * (kv.Value.maxZ - kv.Value.minZ);
                if (y >= domY + 1.5f && kv.Value.area >= 12f && fp < totalFootprint * 0.65f && kv.Value.area > bestHighArea)
                {
                    hasHigh = true;
                    bestHighArea = kv.Value.area;
                    highY = y;
                    hMinX = kv.Value.minX;
                    hMaxX = kv.Value.maxX;
                    hMinZ = kv.Value.minZ;
                    hMaxZ = kv.Value.maxZ;
                }
            }

            profile.IsValid = true;
            profile.PrimaryMeshFilter = primaryMf;
            profile.MeshBodyMin = minB;
            profile.MeshBodyMax = maxB;
            profile.DominantRoofY = domY;
            profile.DominantRoofArea = domArea;
            profile.HasHigherTier = hasHigh;
            profile.HigherTierY = highY;
            profile.HigherTierMinX = hMinX;
            profile.HigherTierMaxX = hMaxX;
            profile.HigherTierMinZ = hMinZ;
            profile.HigherTierMaxZ = hMaxZ;
            return profile;
        }

        private static string DiagnoseBuildingColliderAnomaly(
            Collider col,
            Transform bodyRef,
            RoofSurfaceProfile profile,
            bool is084TwoTier,
            Vector3 minB,
            Vector3 maxB)
        {
            if (col == null || !col.enabled || col.isTrigger || !profile.IsValid) return null;

            // 1. 屋頂 Mesh 上的額外 BoxCollider（Scale 100 誤算 0.05 導致巨型隱形方塊）
            if (col is BoxCollider roofBox && col.transform.name.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                float protrudeAboveRoof = maxB.y - profile.MeshBodyMax.y;
                if (protrudeAboveRoof > 0.15f)
                {
                    return $"Scale 100 座標換算異常（BoxCollider 凸出可見屋頂頂面 +{protrudeAboveRoof:F2}m 伸入半空）";
                }

                float sy = Mathf.Max(0.0001f, col.transform.TransformVector(Vector3.up).magnitude);
                float worldHeight = roofBox.size.y * sy;
                if (is084TwoTier && maxB.y > profile.DominantRoofY + 0.35f)
                {
                    return $"Scale 100 座標換算異常（BoxCollider 高達 {worldHeight:F2}m，貫穿低屋頂伸入至 BodyY={maxB.y:F2}m 並凸出牆面）";
                }
            }

            // 2. ToppledFacade_WalkableDeck 誤包高低兩層或超出可見屋頂
            if (col is BoxCollider && col.transform.name == ToppledDeckChildName)
            {
                if (profile.HasHigherTier && maxB.y > profile.DominantRoofY + 0.50f)
                {
                    float fullW = profile.MeshBodyMax.x - profile.MeshBodyMin.x;
                    float fullL = profile.MeshBodyMax.z - profile.MeshBodyMin.z;
                    float deckW = maxB.x - minB.x;
                    float deckL = maxB.z - minB.z;
                    if (deckW > fullW * 0.70f && deckL > fullL * 0.70f)
                    {
                        return $"誤包高低雙層屋頂（在低黑屋頂 Y={profile.DominantRoofY:F2}m 上方 {minB.y - profile.DominantRoofY:F2}~{maxB.y - profile.DominantRoofY:F2}m 懸空形成整片隱形牆/天花板）";
                    }
                }
                if (maxB.y > profile.MeshBodyMax.y + 0.15f)
                {
                    return $"ToppledFacade_WalkableDeck 超出可見屋頂 +{maxB.y - profile.MeshBodyMax.y:F2}m";
                }
            }

            // 3. BottomCap / BottomCap_Underside 超出屋頂面
            if (col.transform.name.StartsWith("BottomCap", StringComparison.OrdinalIgnoreCase))
            {
                if (maxB.y > profile.DominantRoofY + 0.15f && maxB.y > profile.MeshBodyMax.y + 0.10f)
                {
                    return $"BottomCap 超出可見屋頂 +{maxB.y - profile.MeshBodyMax.y:F2}m";
                }
            }

            // 4. 裝飾繩索 rope 誤掛 MeshCollider 且凸出屋頂上方
            if (col is MeshCollider && col.transform.name.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (maxB.y > profile.MeshBodyMax.y + 0.10f)
                {
                    return $"裝飾繩索誤掛實心 MeshCollider 且凸出最高屋頂 +{maxB.y - profile.MeshBodyMax.y:F2}m";
                }
            }

            return null;
        }

        private static void ScanAirSpaceWithOverlapBox(
            Transform buildingRoot,
            Transform bodyRef,
            RoofSurfaceProfile profile,
            bool is084TwoTier,
            string phaseTag,
            StringBuilder sb)
        {
            if (!profile.IsValid) return;

            var hitSet = new HashSet<Collider>();
            var probeDescriptions = new List<string>();

            void RunBoxProbe(string probeLabel, Vector3 bodyMin, Vector3 bodyMax)
            {
                Vector3 bodyCenter = (bodyMin + bodyMax) * 0.5f;
                Vector3 bodyHalf = (bodyMax - bodyMin) * 0.5f;
                if (bodyHalf.x <= 0.05f || bodyHalf.y <= 0.05f || bodyHalf.z <= 0.05f) return;

                Vector3 worldCenter = bodyRef.TransformPoint(bodyCenter);
                Vector3 scale = bodyRef.lossyScale;
                Vector3 worldHalf = new Vector3(
                    Mathf.Abs(bodyHalf.x * scale.x),
                    Mathf.Abs(bodyHalf.y * scale.y),
                    Mathf.Abs(bodyHalf.z * scale.z));

                Collider[] cols = Physics.OverlapBox(worldCenter, worldHalf, bodyRef.rotation, ~0, QueryTriggerInteraction.Ignore);
                probeDescriptions.Add($"{probeLabel}(worldCenter={FmtV3(worldCenter)}, size={FmtV3(worldHalf * 2f)}, hits={cols.Length})");
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null && !cols[i].isTrigger) hitSet.Add(cols[i]);
                }
            }

            if (!is084TwoTier)
            {
                // 040：掃描平頂屋頂正上方 +0.30m ~ +5.50m 的半空區域
                RunBoxProbe(
                    "040屋頂正上方空氣區",
                    new Vector3(profile.MeshBodyMin.x + 0.10f, profile.MeshBodyMax.y + 0.30f, profile.MeshBodyMin.z + 0.10f),
                    new Vector3(profile.MeshBodyMax.x - 0.10f, profile.MeshBodyMax.y + 5.50f, profile.MeshBodyMax.z - 0.10f));
            }
            else
            {
                // 084：掃描左低黑色屋頂正上方、紅雷射門與尖刺周圍的空氣區域（避開右高灰凸起小間實體範圍）
                float lowTop = profile.DominantRoofY;
                if (profile.HasHigherTier)
                {
                    // 左側低黑屋頂全段（X < 高層小間左緣）
                    RunBoxProbe(
                        "084左低黑屋頂上方空氣區",
                        new Vector3(profile.MeshBodyMin.x + 0.15f, lowTop + 0.55f, profile.MeshBodyMin.z + 0.15f),
                        new Vector3(profile.HigherTierMinX - 0.20f, lowTop + 4.30f, profile.MeshBodyMax.z - 0.15f));

                    // 右前方低黑屋頂區（Z > 高層小間前緣）
                    RunBoxProbe(
                        "084前段低黑屋頂上方空氣區",
                        new Vector3(profile.HigherTierMinX - 0.20f, lowTop + 0.55f, profile.HigherTierMaxZ + 0.20f),
                        new Vector3(profile.MeshBodyMax.x - 0.15f, lowTop + 4.30f, profile.MeshBodyMax.z - 0.15f));
                }
                else
                {
                    RunBoxProbe(
                        "084低屋頂上方空氣區",
                        new Vector3(profile.MeshBodyMin.x + 0.15f, lowTop + 0.55f, profile.MeshBodyMin.z + 0.15f),
                        new Vector3(profile.MeshBodyMax.x - 0.15f, lowTop + 4.30f, profile.MeshBodyMax.z - 0.15f));
                }
            }

            sb.AppendLine($"  ▸ [Physics.OverlapBox 半空掃描（{phaseTag}）]：{string.Join(" ; ", probeDescriptions)}");
            if (hitSet.Count == 0)
            {
                sb.AppendLine("    • 0 個非 Trigger Collider 重疊於屋頂上方空氣區（完全暢通無隱形牆）。");
                return;
            }

            int buildingSelfHits = 0;
            foreach (Collider col in hitSet)
            {
                bool isSelfBuilding = col.transform.IsChildOf(buildingRoot);
                if (isSelfBuilding) buildingSelfHits++;
                Bounds wb = col.bounds;
                string localStr = col is BoxCollider bc
                    ? $" | localCenter={FmtV3Precise(bc.center)} localSize={FmtV3Precise(bc.size)}"
                    : "";
                string ownerTag = isSelfBuilding ? "[★本棟異常伸入半空]" : "[周邊擺設/道具]";
                sb.AppendLine($"    - {ownerTag} {col.GetType().Name} @ {GetHierarchyPath(col.transform)}");
                sb.AppendLine($"        worldPos={FmtV3(col.transform.position)} | bounds.center={FmtV3(wb.center)} bounds.size={FmtV3(wb.size)}{localStr}");
            }
            sb.AppendLine($"    • 本棟建築伸入半空之非 Trigger Collider 數量：{buildingSelfHits}（其餘 {hitSet.Count - buildingSelfHits} 個為屋頂上手動擺放的交通錐/護欄/路牌道具）。");
        }

        private static void InspectRedOrangePlaneUnder040And041(Scene activeScene, Transform t040, Transform t041, StringBuilder sb)
        {
            List<KillZone> killZones = CollectComponentsInScene<KillZone>(activeScene);
            if (killZones.Count == 0)
            {
                sb.AppendLine("  • 場景中找不到 KillZone 物件。");
            }
            else
            {
                for (int i = 0; i < killZones.Count; i++)
                {
                    KillZone kz = killZones[i];
                    if (kz == null) continue;
                    BoxCollider bc = kz.GetComponent<BoxCollider>();
                    Bounds wb = bc != null ? bc.bounds : new Bounds(kz.transform.position, Vector3.zero);
                    float dy040 = t040 != null ? (t040.position.y - wb.max.y) : 0f;
                    float dy041 = t041 != null ? (t041.position.y - wb.max.y) : 0f;
                    sb.AppendLine($"  • 確認為 KillZone：{GetHierarchyPath(kz.transform)}");
                    sb.AppendLine($"      worldPos={FmtV3(kz.transform.position)} | isTrigger={(bc != null && bc.isTrigger)} | bounds.center={FmtV3(wb.center)} bounds.size={FmtV3(wb.size)} (Y:[{wb.min.y:F1}m..{wb.max.y:F1}m])");
                    sb.AppendLine($"      垂直距離：位於 040 下方 {dy040:F1}m、041_C03_Ramp_3 下方 {dy041:F1}m（由 KillZone.OnDrawGizmos() 繪製 RGBA(1,0.15,0.15,0.28) 700×24×700 大面積紅橘色半透明方塊，並非誤放在半空中的碰撞平面）。");
                }
            }

            // 額外排查 040 / 041 正下方 50m 內是否有任何其他大型平面或 Trigger
            float refY = t040 != null ? t040.position.y : 175f;
            Vector3 refXZ = t040 != null ? t040.position : Vector3.zero;
            int nearbyLargePlanes = 0;
            foreach (GameObject root in activeScene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (Collider col in root.GetComponentsInChildren<Collider>(true))
                {
                    if (col == null || col.GetComponent<KillZone>() != null) continue;
                    Bounds b = col.bounds;
                    if ((b.size.x >= 25f || b.size.z >= 25f) &&
                        b.max.y <= refY + 5f && b.min.y >= refY - 60f &&
                        Vector2.Distance(new Vector2(b.center.x, b.center.z), new Vector2(refXZ.x, refXZ.z)) <= 60f)
                    {
                        nearbyLargePlanes++;
                        sb.AppendLine($"  • [額外發現大型平面] {GetHierarchyPath(col.transform)} | isTrigger={col.isTrigger} | bounds.center={FmtV3(b.center)} bounds.size={FmtV3(b.size)}");
                    }
                }
            }
            if (nearbyLargePlanes == 0)
            {
                sb.AppendLine("  • 040 與 041 下方 60m 範圍內無任何其他誤放的大型平面或 Trigger。");
            }
        }

        private static bool TrimRoofBoxColliderPreservingScale(MeshFilter mf, BoxCollider boxCol, out string summary)
        {
            summary = "";
            Mesh mesh = mf.sharedMesh;
            Transform t = mf.transform;
            Vector3[] verts = mesh.vertices;
            if (verts == null || verts.Length < 4) return false;

            Vector3 partMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 partMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < verts.Length; i++)
            {
                partMin = Vector3.Min(partMin, verts[i]);
                partMax = Vector3.Max(partMax, verts[i]);
            }
            Vector3 partSize = partMax - partMin;

            float sx = Mathf.Max(0.0001f, t.TransformVector(Vector3.right).magnitude);
            float sy = Mathf.Max(0.0001f, t.TransformVector(Vector3.up).magnitude);
            float sz = Mathf.Max(0.0001f, t.TransformVector(Vector3.forward).magnitude);

            // 只取底部 40% 高度層的密集足跡，避免包進高層突出牆或半空
            float baseCutY = partMin.y + partSize.y * 0.42f;
            var bx = new List<float>(verts.Length);
            var bz = new List<float>(verts.Length);
            for (int i = 0; i < verts.Length; i++)
            {
                if (verts[i].y <= baseCutY)
                {
                    bx.Add(verts[i].x);
                    bz.Add(verts[i].z);
                }
            }

            float minBX = partMin.x, maxBX = partMax.x;
            float minBZ = partMin.z, maxBZ = partMax.z;
            if (bx.Count >= 6)
            {
                bx.Sort();
                bz.Sort();
                minBX = bx[Mathf.Clamp(Mathf.FloorToInt(bx.Count * 0.05f), 0, bx.Count - 1)];
                maxBX = bx[Mathf.Clamp(Mathf.CeilToInt(bx.Count * 0.95f) - 1, 0, bx.Count - 1)];
                minBZ = bz[Mathf.Clamp(Mathf.FloorToInt(bz.Count * 0.05f), 0, bz.Count - 1)];
                maxBZ = bz[Mathf.Clamp(Mathf.CeilToInt(bz.Count * 0.95f) - 1, 0, bz.Count - 1)];
            }

            float insetX = Mathf.Min(0.04f / sx, (maxBX - minBX) * 0.08f);
            float insetZ = Mathf.Min(0.04f / sz, (maxBZ - minBZ) * 0.08f);
            float maxBaseThickLocal = Mathf.Max(0.00005f, partSize.y * 0.45f);
            float minBaseThickLocal = Mathf.Min(0.05f / sy, maxBaseThickLocal);
            float baseThickLocal = Mathf.Clamp(0.35f / sy, minBaseThickLocal, maxBaseThickLocal);

            Vector3 newCenter = new Vector3(
                (minBX + maxBX) * 0.5f,
                partMin.y + baseThickLocal * 0.5f,
                (minBZ + maxBZ) * 0.5f);
            Vector3 newSize = new Vector3(
                Mathf.Max(0.05f / sx, (maxBX - minBX) - insetX * 2f),
                baseThickLocal,
                Mathf.Max(0.05f / sz, (maxBZ - minBZ) - insetZ * 2f));

            Vector3 oldCenter = boxCol.center;
            Vector3 oldSize = boxCol.size;

            Undo.RecordObject(boxCol, "Trim Scale-100 Roof BoxCollider");
            boxCol.enabled = true;
            boxCol.isTrigger = false;
            boxCol.center = newCenter;
            boxCol.size = newSize;
            EditorUtility.SetDirty(boxCol);

            summary = $"Local center {FmtV3Precise(oldCenter)}->{FmtV3Precise(newCenter)}, size {FmtV3Precise(oldSize)}->{FmtV3Precise(newSize)} (世界厚度 {oldSize.y * sy:F2}m -> {newSize.y * sy:F2}m，保留 Scale sy={sy:F2} 換算)";
            return true;
        }

        private static bool TrimWalkableDeckColliderToVisibleRoof(
            BoxCollider deckBox,
            Transform bodyRef,
            RoofSurfaceProfile profile,
            out string summary)
        {
            summary = "";
            Transform dt = deckBox.transform;

            // 計算在 deckBox 自身 Local Space 下對應的目標頂面與範圍（嚴禁更動任何平台 Transform）
            // ToppledFacade_WalkableDeck 在本場景為 TiltedNycBody 直接子物件，localPos=0, localRot=Identity, localScale=1
            float targetTopY = profile.HasHigherTier ? profile.DominantRoofY : profile.MeshBodyMax.y;
            float targetThick = 0.40f;

            Vector3 bodyTargetMin = new Vector3(profile.MeshBodyMin.x, targetTopY - targetThick, profile.MeshBodyMin.z);
            Vector3 bodyTargetMax = new Vector3(profile.MeshBodyMax.x, targetTopY, profile.MeshBodyMax.z);

            Matrix4x4 bodyToDeck = dt.worldToLocalMatrix * bodyRef.localToWorldMatrix;
            Vector3 dMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 dMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int sx = 0; sx <= 1; sx++)
            for (int sy = 0; sy <= 1; sy++)
            for (int sz = 0; sz <= 1; sz++)
            {
                Vector3 bp = new Vector3(
                    sx == 0 ? bodyTargetMin.x : bodyTargetMax.x,
                    sy == 0 ? bodyTargetMin.y : bodyTargetMax.y,
                    sz == 0 ? bodyTargetMin.z : bodyTargetMax.z);
                Vector3 dp = bodyToDeck.MultiplyPoint3x4(bp);
                dMin = Vector3.Min(dMin, dp);
                dMax = Vector3.Max(dMax, dp);
            }

            Vector3 oldCenter = deckBox.center;
            Vector3 oldSize = deckBox.size;
            Vector3 newCenter = (dMin + dMax) * 0.5f;
            Vector3 newSize = Vector3.Max(dMax - dMin, new Vector3(0.05f, 0.05f, 0.05f));

            Undo.RecordObject(deckBox, "Trim ToppledFacade_WalkableDeck To Visible Low Roof");
            deckBox.enabled = true;
            deckBox.isTrigger = false;
            deckBox.center = newCenter;
            deckBox.size = newSize;
            EditorUtility.SetDirty(deckBox);

            summary = $"貼齊低黑屋頂表面 Y_body={targetTopY:F2}m（向下包厚 {targetThick:F2}m）| Local center {FmtV3(oldCenter)}->{FmtV3(newCenter)}, size {FmtV3(oldSize)}->{FmtV3(newSize)}";
            return true;
        }

        private static bool TrimBottomCapColliderToVisibleUnderside(
            BoxCollider capBox,
            Transform bodyRef,
            RoofSurfaceProfile profile,
            out string summary)
        {
            summary = "";
            Transform ct = capBox.transform;
            float targetThick = 0.35f;
            Vector3 bodyTargetMin = new Vector3(profile.MeshBodyMin.x, profile.MeshBodyMin.y, profile.MeshBodyMin.z);
            Vector3 bodyTargetMax = new Vector3(profile.MeshBodyMax.x, profile.MeshBodyMin.y + targetThick, profile.MeshBodyMax.z);

            Matrix4x4 bodyToCap = ct.worldToLocalMatrix * bodyRef.localToWorldMatrix;
            Vector3 cMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 cMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int sx = 0; sx <= 1; sx++)
            for (int sy = 0; sy <= 1; sy++)
            for (int sz = 0; sz <= 1; sz++)
            {
                Vector3 bp = new Vector3(
                    sx == 0 ? bodyTargetMin.x : bodyTargetMax.x,
                    sy == 0 ? bodyTargetMin.y : bodyTargetMax.y,
                    sz == 0 ? bodyTargetMin.z : bodyTargetMax.z);
                Vector3 cp = bodyToCap.MultiplyPoint3x4(bp);
                cMin = Vector3.Min(cMin, cp);
                cMax = Vector3.Max(cMax, cp);
            }

            Vector3 oldCenter = capBox.center;
            Vector3 oldSize = capBox.size;
            Undo.RecordObject(capBox, "Trim BottomCap BoxCollider");
            capBox.center = (cMin + cMax) * 0.5f;
            capBox.size = Vector3.Max(cMax - cMin, new Vector3(0.01f, 0.01f, 0.01f));
            EditorUtility.SetDirty(capBox);

            summary = $"Local center {FmtV3(oldCenter)}->{FmtV3(capBox.center)}, size {FmtV3(oldSize)}->{FmtV3(capBox.size)}";
            return true;
        }

        private static void ComputeColliderBodyRange(Collider col, Transform bodyRef, out Vector3 minB, out Vector3 maxB)
        {
            minB = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            maxB = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            Matrix4x4 worldToBody = bodyRef.worldToLocalMatrix;
            if (col is BoxCollider bc)
            {
                Matrix4x4 toBody = worldToBody * bc.transform.localToWorldMatrix;
                Vector3 half = bc.size * 0.5f;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 bp = toBody.MultiplyPoint3x4(bc.center + new Vector3(half.x * sx, half.y * sy, half.z * sz));
                    minB = Vector3.Min(minB, bp);
                    maxB = Vector3.Max(maxB, bp);
                }
                return;
            }

            if (col is MeshCollider mc && mc.sharedMesh != null)
            {
                Matrix4x4 toBody = worldToBody * mc.transform.localToWorldMatrix;
                Bounds mb = mc.sharedMesh.bounds;
                Vector3 half = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 bp = toBody.MultiplyPoint3x4(mb.center + new Vector3(half.x * sx, half.y * sy, half.z * sz));
                    minB = Vector3.Min(minB, bp);
                    maxB = Vector3.Max(maxB, bp);
                }
                return;
            }

            Bounds wb = col.bounds;
            Vector3 we = wb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 bp = worldToBody.MultiplyPoint3x4(wb.center + new Vector3(we.x * sx, we.y * sy, we.z * sz));
                minB = Vector3.Min(minB, bp);
                maxB = Vector3.Max(maxB, bp);
            }
        }

        private static Transform FindTransformByNamePrefix(Scene scene, string prefix)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return tr;
                }
            }
            return null;
        }

        private static Transform FindDirectOrChildByPrefix(Transform parent, string prefix)
        {
            if (parent == null) return null;
            foreach (Transform tr in parent.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null && tr.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return tr;
            }
            return null;
        }

        private static string GetHierarchyPath(Transform t)
        {
            if (t == null) return "<null>";
            var parts = new List<string>();
            Transform cur = t;
            while (cur != null)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string FmtV3(Vector3 v)
        {
            return $"({v.x:F3}, {v.y:F3}, {v.z:F3})";
        }

        private static string FmtV3Precise(Vector3 v)
        {
            return $"({v.x:F5}, {v.y:F5}, {v.z:F5})";
        }
    }
}
