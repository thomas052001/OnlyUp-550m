using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ParkourTraps.Player;

namespace OnlyUp.EditorTools
{
    public static class ChainedCourseBuilder
    {
        private const string CourseRootName = "--- CHAINED_TRAP_COURSE ---";
        private const string PlatformPrefabDir = "Assets/Prefabs/TrapPlatforms";

        private const string PrefabSafePad = PlatformPrefabDir + "/Checkpoint_SafePad_6x6.prefab";
        private const string PrefabDeck    = PlatformPrefabDir + "/TrapDeck_Flat_10x10.prefab";
        private const string PrefabBridge  = PlatformPrefabDir + "/TrapBridge_Wide_4x16.prefab";
        private const string PrefabBeam    = PlatformPrefabDir + "/TrapBeam_Narrow_1.5x12.prefab";
        private const string PrefabRamp    = PlatformPrefabDir + "/TrapRamp_LogSlope_5x16.prefab";

        // 預設值對應 ThirdPersonParkourController.cs 與 Player_RagdollTest.prefab 的實際物理參數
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

        // 依 ThirdPersonParkourController.cs 推算出的預設安全跳躍上限（75%）：
        //   v0 = sqrt(2 * 19.6 * 2.05) = 8.9644 m/s
        //   maxJumpHeight = 2.05 m -> safeJumpHeight = 1.5375 m
        //   tUp = 0.4574 s, tDown(含 0.72x 重力與 5.5 m/s 緩降上限) = 0.5676 s -> tAir = 1.0250 s
        //   maxJumpDistance(衝刺) = 6.8 * 1.0250 = 6.970 m -> safeJumpDistance = 5.227 m
        public static float safeJumpHeight   = 1.5375f;
        public static float safeJumpDistance = 5.227f;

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
            public float MaxJumpDistanceWalk;
            public float SafeJumpHeight;
            public float SafeJumpDistance;
            public string SourceLabel;

            /// <summary>
            /// 計算跳上高度差 deltaY 時，仍保有 75% 安全餘裕的最大水平距離。
            /// </summary>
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

        private struct PlatformCursor
        {
            public Vector3 ExitTopCenter;
            public Vector3 Forward;
            public float HalfWidth;
            public float Length;
        }

        private struct SlotSpec
        {
            public string Name;
            public Vector3 LocalOffset; // 相對於平台頂面中心（X=右, Y=上方偏移, Z=前方）
            public float LocalYaw;

            public SlotSpec(string name, Vector3 localOffset, float localYaw = 0f)
            {
                Name = name;
                LocalOffset = localOffset;
                LocalYaw = localYaw;
            }
        }

        [MenuItem("Tools/LevelDesign/Build Chained Trap Course")]
        public static void BuildChainedTrapCourse()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[ChainedCourseBuilder] 找不到有效的開啟中場景。");
                return;
            }

            // 載入 5 種模組化平台 Prefab
            GameObject safePadPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabSafePad);
            GameObject deckPrefab    = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDeck);
            GameObject bridgePrefab  = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabBridge);
            GameObject beamPrefab    = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabBeam);
            GameObject rampPrefab    = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabRamp);

            if (safePadPrefab == null || deckPrefab == null || bridgePrefab == null || beamPrefab == null || rampPrefab == null)
            {
                Debug.LogError(
                    "[ChainedCourseBuilder] 缺少 TrapPlatforms Prefab！請先執行選單 " +
                    "Tools > LevelDesign > Generate Trap Platforms 生成 5 種平台後再試。");
                return;
            }

            // 1. 讀取並計算角色跳躍能力（優先讀取場景中的 Player_RagdollTest，否則讀取 Prefab / 腳本預設）
            JumpMetrics metrics = CalculateJumpMetrics(activeScene);
            safeJumpHeight = metrics.SafeJumpHeight;
            safeJumpDistance = metrics.SafeJumpDistance;

            // 2. 決定起點位置（優先採用目前選取物件，否則採用 Player_RagdollTest）
            Vector3 startOrigin = ResolveStartOrigin(activeScene, out string startSource);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Build Chained Trap Course");
            int undoGroup = Undo.GetCurrentGroup();

            // 若場景已有總父物件，先清除重建（支援 Undo）
            RemoveExistingCourseRoot(activeScene);

            GameObject courseRoot = new GameObject(CourseRootName);
            SceneManager.MoveGameObjectToScene(courseRoot, activeScene);
            Undo.RegisterCreatedObjectUndo(courseRoot, "Create Chained Trap Course Root");
            courseRoot.transform.position = startOrigin;
            courseRoot.transform.rotation = Quaternion.identity;

            Transform stage1Parent = CreateStageGroup("Stage1_Tutorial", courseRoot.transform);
            Transform stage1SlotsParent = CreateStageGroup("TrapSlots", stage1Parent);
            Transform stage2Parent = CreateStageGroup("Stage2_Combo", courseRoot.transform);
            Transform stage2SlotsParent = CreateStageGroup("TrapSlots", stage2Parent);
            Transform stage3Parent = CreateStageGroup("Stage3_HighPressure", courseRoot.transform);
            Transform stage3SlotsParent = CreateStageGroup("TrapSlots", stage3Parent);

            int totalPlatforms = 0;
            int stage1Slots = 0;
            int stage2Slots = 0;
            int stage3Slots = 0;

            // =========================================================================
            // Stage 1：前段教學（平臺跳躍、尖刺、單雷射橋、窄平衡木、存檔點 1）
            // =========================================================================
            PlatformCursor cursor = PlaceStartFlatPlatform(
                safePadPrefab, "01_Start_SafePad", stage1Parent, stage1SlotsParent,
                startOrigin, Vector3.forward, width: 6f, length: 6f,
                new[]
                {
                    new SlotSpec("[SLOT_Start_Spawn]", new Vector3(0f, 0.1f, -1.2f))
                },
                ref totalPlatforms, ref stage1Slots);

            cursor = PlaceNextFlatPlatform(
                deckPrefab, "02_S1_Deck_Spikes", stage1Parent, stage1SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.4f, desiredDeltaY: 0.8f, width: 10f, length: 10f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Spikes]", new Vector3(-2.2f, 0.05f, -1.2f)),
                    new SlotSpec("[SLOT_Spikes]", new Vector3( 2.2f, 0.05f,  1.6f))
                },
                ref totalPlatforms, ref stage1Slots);

            cursor = PlaceNextFlatPlatform(
                bridgePrefab, "03_S1_Bridge_Laser", stage1Parent, stage1SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.6f, desiredDeltaY: 0.9f, width: 4f, length: 16f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f, -3.5f)),
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f,  3.5f))
                },
                ref totalPlatforms, ref stage1Slots);

            cursor = PlaceNextFlatPlatform(
                beamPrefab, "04_S1_Beam_Balance", stage1Parent, stage1SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.4f, desiredDeltaY: 0.8f, width: 1.5f, length: 12f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f, 0f))
                },
                ref totalPlatforms, ref stage1Slots);

            cursor = PlaceNextFlatPlatform(
                safePadPrefab, "05_S1_Checkpoint1_SafePad", stage1Parent, stage1SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.5f, desiredDeltaY: 1.0f, width: 6f, length: 6f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Checkpoint_1]", new Vector3(0f, 0.05f, 0f))
                },
                ref totalPlatforms, ref stage1Slots);

            // =========================================================================
            // Stage 2：中段組合（地雷陣、滾木斜坡、地雷+尖刺複合、雷射長橋、存檔點 2）
            // =========================================================================
            cursor = PlaceNextFlatPlatform(
                deckPrefab, "06_S2_Deck_Minefield", stage2Parent, stage2SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.7f, desiredDeltaY: 1.0f, width: 10f, length: 10f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Landmine]", new Vector3(-2.4f, 0.05f, -2.0f)),
                    new SlotSpec("[SLOT_Landmine]", new Vector3( 2.4f, 0.05f, -1.6f)),
                    new SlotSpec("[SLOT_Landmine]", new Vector3(-2.0f, 0.05f,  2.2f)),
                    new SlotSpec("[SLOT_Landmine]", new Vector3( 2.2f, 0.05f,  2.0f))
                },
                ref totalPlatforms, ref stage2Slots);

            cursor = PlaceNextRampPlatform(
                rampPrefab, "07_S2_Ramp_RollingLog", stage2Parent, stage2SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.5f, desiredDeltaY: 0.8f, metrics,
                addMidRampSpikes: true, addRampMines: false,
                ref totalPlatforms, ref stage2Slots);

            cursor = PlaceNextFlatPlatform(
                deckPrefab, "08_S2_Deck_SpikeMineCombo", stage2Parent, stage2SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.6f, desiredDeltaY: 0.9f, width: 10f, length: 10f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Spikes]",   new Vector3(-2.2f, 0.05f, -1.8f)),
                    new SlotSpec("[SLOT_Landmine]", new Vector3( 2.2f, 0.05f, -1.0f)),
                    new SlotSpec("[SLOT_Landmine]", new Vector3(-1.8f, 0.05f,  2.0f)),
                    new SlotSpec("[SLOT_Spikes]",   new Vector3( 2.2f, 0.05f,  2.2f))
                },
                ref totalPlatforms, ref stage2Slots);

            cursor = PlaceNextFlatPlatform(
                bridgePrefab, "09_S2_Bridge_LaserGauntlet", stage2Parent, stage2SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.7f, desiredDeltaY: 1.0f, width: 4f, length: 16f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f, -4.8f)),
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f,  0.0f)),
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f,  4.8f))
                },
                ref totalPlatforms, ref stage2Slots);

            cursor = PlaceNextFlatPlatform(
                safePadPrefab, "10_S2_Checkpoint2_SafePad", stage2Parent, stage2SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.6f, desiredDeltaY: 1.0f, width: 6f, length: 6f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Checkpoint_2]", new Vector3(0f, 0.05f, 0f))
                },
                ref totalPlatforms, ref stage2Slots);

            // =========================================================================
            // Stage 3：後段高壓（交錯雷射窄木、高壓旋轉+雷雷平台、連續精準木、終極滾木坡、最終衝刺橋、終點台）
            // =========================================================================
            cursor = PlaceNextFlatPlatform(
                beamPrefab, "11_S3_Beam_Crossfire", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.7f, desiredDeltaY: 1.1f, width: 1.5f, length: 12f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f, -2.8f)),
                    new SlotSpec("[SLOT_Laser]", new Vector3(0f, 0.05f,  2.8f))
                },
                ref totalPlatforms, ref stage3Slots);

            cursor = PlaceNextFlatPlatform(
                deckPrefab, "12_S3_Deck_ChaosArena", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.8f, desiredDeltaY: 1.1f, width: 10f, length: 10f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_CrossWood]", new Vector3( 0.0f, 0.05f,  0.0f)),
                    new SlotSpec("[SLOT_Landmine]",  new Vector3(-3.0f, 0.05f, -2.6f)),
                    new SlotSpec("[SLOT_Landmine]",  new Vector3( 3.0f, 0.05f,  2.6f)),
                    new SlotSpec("[SLOT_Spikes]",    new Vector3(-3.0f, 0.05f,  2.6f)),
                    new SlotSpec("[SLOT_Spikes]",    new Vector3( 3.0f, 0.05f, -2.6f))
                },
                ref totalPlatforms, ref stage3Slots);

            cursor = PlaceNextFlatPlatform(
                beamPrefab, "13_S3_Beam_PrecisionJump", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.8f, desiredDeltaY: 1.1f, width: 1.5f, length: 12f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Spikes]", new Vector3(0f, 0.05f, -2.4f)),
                    new SlotSpec("[SLOT_Laser]",  new Vector3(0f, 0.05f,  2.6f))
                },
                ref totalPlatforms, ref stage3Slots);

            cursor = PlaceNextRampPlatform(
                rampPrefab, "14_S3_Ramp_FinalLogRush", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.8f, desiredDeltaY: 1.0f, metrics,
                addMidRampSpikes: false, addRampMines: true,
                ref totalPlatforms, ref stage3Slots);

            cursor = PlaceNextFlatPlatform(
                bridgePrefab, "15_S3_Bridge_FinalLaserRun", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 90f, desiredGap: 2.8f, desiredDeltaY: 1.1f, width: 4f, length: 16f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Laser]",  new Vector3( 0.0f, 0.05f, -5.0f)),
                    new SlotSpec("[SLOT_Spikes]", new Vector3(-0.8f, 0.05f, -1.6f)),
                    new SlotSpec("[SLOT_Laser]",  new Vector3( 0.0f, 0.05f,  1.2f)),
                    new SlotSpec("[SLOT_Spikes]", new Vector3( 0.8f, 0.05f,  3.8f)),
                    new SlotSpec("[SLOT_Laser]",  new Vector3( 0.0f, 0.05f,  5.6f))
                },
                ref totalPlatforms, ref stage3Slots);

            cursor = PlaceNextFlatPlatform(
                safePadPrefab, "16_S3_Finish_SafePad", stage3Parent, stage3SlotsParent, cursor,
                turnYaw: 0f, desiredGap: 2.8f, desiredDeltaY: 1.1f, width: 6f, length: 6f, metrics,
                new[]
                {
                    new SlotSpec("[SLOT_Finish]", new Vector3(0f, 0.05f, 0f))
                },
                ref totalPlatforms, ref stage3Slots);

            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = courseRoot;
            EditorSceneManager.MarkSceneDirty(activeScene);

            float totalClimb = cursor.ExitTopCenter.y - startOrigin.y;
            int totalSlots = stage1Slots + stage2Slots + stage3Slots;

            var report = new StringBuilder();
            report.AppendLine("[ChainedCourseBuilder] 跳躍物理推算與 Chained 陷阱路線生成完成！");
            AppendJumpMetricsReport(report, metrics);
            report.AppendLine($"  • 起點來源：{startSource} ({startOrigin})");
            report.AppendLine($"  • 總平台數：{totalPlatforms} 座（總爬升高度約 +{totalClimb:F2} m）");
            report.AppendLine($"  • 陷阱擺放提示點總數：{totalSlots} 個");
            report.AppendLine($"      - Stage 1（前段教學）：{stage1Slots} 個提示點");
            report.AppendLine($"      - Stage 2（中段組合）：{stage2Slots} 個提示點");
            report.AppendLine($"      - Stage 3（後段高壓）：{stage3Slots} 個提示點");
            Debug.Log(report.ToString());
        }

        [MenuItem("Tools/LevelDesign/Insert Trap Platform At Selection")]
        public static void InsertTrapPlatformAtSelection()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[ChainedCourseBuilder] 找不到有效的開啟中場景。");
                return;
            }

            GameObject selected = Selection.activeGameObject;
            if (selected == null)
            {
                Debug.LogWarning("[ChainedCourseBuilder] 請先在場景中選取一個建築或平台物件，再執行 Insert Trap Platform At Selection。");
                return;
            }

            GameObject deckPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDeck);
            if (deckPrefab == null)
            {
                Debug.LogError("[ChainedCourseBuilder] 找不到 TrapDeck_Flat_10x10.prefab，請先執行 Tools > LevelDesign > Generate Trap Platforms。");
                return;
            }

            JumpMetrics metrics = CalculateJumpMetrics(activeScene);
            safeJumpHeight = metrics.SafeJumpHeight;
            safeJumpDistance = metrics.SafeJumpDistance;

            // 取得選取物件的實際世界包圍盒（支援 World_2KM 房屋與模組物件）
            Bounds bounds = ComputeWorldBounds(selected);

            // 若選取的是我們生成的陷阱平台，沿該平台正前方延伸；否則以 Scene 視窗水平視角方向延伸（方便對齊 World_2KM 建築）
            Vector3 direction = ResolveInsertDirection(selected);

            float deltaY = Mathf.Min(1.0f, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(deltaY);
            float gap = Mathf.Min(2.8f, maxSafeGap);

            // 從選取物件包圍盒沿 direction 投射到最外緣，加上安全跳躍間距與新平台半長
            const float newWidth = 10f;
            const float newLength = 10f;
            float selectedExtentAlongDir =
                Mathf.Abs(direction.x) * bounds.extents.x +
                Mathf.Abs(direction.z) * bounds.extents.z;

            Vector3 anchorEdge = new Vector3(bounds.center.x, bounds.max.y, bounds.center.z)
                                 + direction * selectedExtentAlongDir;
            Vector3 newCenter = anchorEdge
                                + direction * (gap + newLength * 0.5f)
                                + Vector3.up * (deltaY - PlatformThickness * 0.5f);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Insert Trap Platform At Selection");
            int undoGroup = Undo.GetCurrentGroup();

            GameObject platform = (GameObject)PrefabUtility.InstantiatePrefab(deckPrefab, activeScene);
            Undo.RegisterCreatedObjectUndo(platform, "Insert Trap Platform");
            platform.name = $"TrapDeck_Inserted_{selected.name}";
            platform.transform.position = newCenter;
            platform.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);

            // 若選取物件在 --- CHAINED_TRAP_COURSE --- 的 Stage 底下則放進同層，否則放進場景根目錄方便整理
            Transform slotParent = null;
            if (selected.transform.parent != null && selected.transform.parent.name.StartsWith("Stage", StringComparison.Ordinal))
            {
                Undo.SetTransformParent(platform.transform, selected.transform.parent, "Parent Inserted Platform");
                slotParent = selected.transform.parent.Find("TrapSlots");
            }

            // 附上 2 個基本陷阱擺放提示點（保持 1:1:1 縮放，方便直接拖放陷阱 Prefab 不變形）
            CreateWorldSlotMarker("[SLOT_Landmine]", platform.transform, slotParent, activeScene, new Vector3(-2.0f, PlatformThickness * 0.5f + 0.05f, 0f), 0f);
            CreateWorldSlotMarker("[SLOT_Spikes]",   platform.transform, slotParent, activeScene, new Vector3( 2.0f, PlatformThickness * 0.5f + 0.05f, 0f), 0f);

            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = platform;
            EditorSceneManager.MarkSceneDirty(activeScene);

            var sb = new StringBuilder();
            sb.AppendLine($"[ChainedCourseBuilder] 已在「{selected.name}」旁對齊生成安全平台：{platform.name}");
            AppendJumpMetricsReport(sb, metrics);
            sb.AppendLine($"  • 實際水平間距：{gap:F2} m（該高度安全上限 {maxSafeGap:F2} m），高度差：+{deltaY:F2} m（安全上限 {metrics.SafeJumpHeight:F2} m）");
            sb.AppendLine($"  • 平台尺寸：{newWidth} x {PlatformThickness} x {newLength}，已附加 2 個陷阱提示點（[SLOT_Landmine]、[SLOT_Spikes]）");
            Debug.Log(sb.ToString());
        }

        // =========================================================================
        // 物理跳躍能力計算（對齊 ThirdPersonParkourController.cs）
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
            string sourceLabel = "ThirdPersonParkourController.cs 預設參數";

            ThirdPersonParkourController controller = FindParkourController(scene, out string foundLabel);
            if (controller != null)
            {
                SerializedObject so = new SerializedObject(controller);
                walkSpeed    = ReadFloatProp(so, "walkSpeed", walkSpeed);
                runSpeed     = ReadFloatProp(so, "runSpeed", runSpeed);
                jumpHeight   = ReadFloatProp(so, "jumpHeight", jumpHeight);
                baseGravity  = ReadFloatProp(so, "baseGravity", baseGravity);
                riseMult     = ReadFloatProp(so, "riseGravityMultiplier", riseMult);
                fallMult     = ReadFloatProp(so, "fallGravityMultiplier", fallMult);
                maxFallSpeed = ReadFloatProp(so, "maxFallSpeed", maxFallSpeed);
                sourceLabel  = foundLabel;
            }

            float gRise = Mathf.Max(0.1f, baseGravity * riseMult);
            float gFall = Mathf.Max(0.1f, baseGravity * fallMult);
            float v0 = Mathf.Sqrt(2f * gRise * jumpHeight);
            float tUp = v0 / gRise;
            float tDown = ComputeFallTime(jumpHeight, gFall, maxFallSpeed);
            float tAir = tUp + tDown;

            float maxDistRun = runSpeed * tAir;
            float maxDistWalk = walkSpeed * tAir;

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
                MaxJumpDistanceWalk = maxDistWalk,
                SafeJumpHeight = jumpHeight * SafetyFactor,
                SafeJumpDistance = maxDistRun * SafetyFactor,
                SourceLabel = sourceLabel
            };
        }

        private static float ComputeFallTime(float dropHeight, float fallGravity, float maxFallSpeed)
        {
            if (dropHeight <= 0f) return 0f;
            float vCap = Mathf.Max(0.5f, maxFallSpeed);
            float tToCap = vCap / fallGravity;
            float distToCap = 0.5f * fallGravity * tToCap * tToCap;

            if (dropHeight <= distToCap)
            {
                return Mathf.Sqrt((2f * dropHeight) / fallGravity);
            }

            float remainingDist = dropHeight - distToCap;
            return tToCap + (remainingDist / vCap);
        }

        private static void AppendJumpMetricsReport(StringBuilder sb, JumpMetrics m)
        {
            sb.AppendLine($"  • 參數來源：{m.SourceLabel}");
            sb.AppendLine($"  • 角色數值：jumpHeight={m.JumpHeight:F2}m, baseGravity={m.BaseGravity:F2} (rise={m.RiseGravity:F2}, fall={m.FallGravity:F2}, maxFallSpeed={m.MaxFallSpeed:F2}), walk={m.WalkSpeed:F2}m/s, run={m.RunSpeed:F2}m/s");
            sb.AppendLine($"  • 推算過程：起跳初速 v0=sqrt(2*gRise*h)={m.TakeoffVelocity:F2}m/s | 上升時間={m.AscentTime:F3}s + 緩降時間={m.FlatDescentTime:F3}s = 滯空 {m.FlatAirTime:F3}s");
            sb.AppendLine($"  • 極限能力：最大跳高={m.MaxJumpHeight:F2}m | 最大水平跳距(衝刺)={m.MaxJumpDistanceRun:F2}m (步行={m.MaxJumpDistanceWalk:F2}m)");
            sb.AppendLine($"  • 安全標準(75%)：safeJumpHeight={m.SafeJumpHeight:F3}m | safeJumpDistance={m.SafeJumpDistance:F3}m（爬升 ΔY=1.1m 時動態安全水平上限={m.ComputeSafeHorizontalGap(1.1f):F2}m）");
        }

        private static ThirdPersonParkourController FindParkourController(Scene scene, out string label)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                ThirdPersonParkourController ctrl = root.GetComponentInChildren<ThirdPersonParkourController>(true);
                if (ctrl != null)
                {
                    label = $"場景物件 {ctrl.gameObject.name} (ThirdPersonParkourController)";
                    return ctrl;
                }
            }

            GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player_RagdollTest.prefab");
            if (playerPrefab != null)
            {
                ThirdPersonParkourController prefabCtrl = playerPrefab.GetComponent<ThirdPersonParkourController>();
                if (prefabCtrl != null)
                {
                    label = "Assets/Prefabs/Player_RagdollTest.prefab (ThirdPersonParkourController)";
                    return prefabCtrl;
                }
            }

            label = "ThirdPersonParkourController.cs 預設參數";
            return null;
        }

        private static float ReadFloatProp(SerializedObject so, string propName, float fallback)
        {
            SerializedProperty prop = so.FindProperty(propName);
            return prop != null ? prop.floatValue : fallback;
        }

        // =========================================================================
        // 平台鋪設與對齊工具
        // =========================================================================

        private static PlatformCursor PlaceStartFlatPlatform(
            GameObject prefab,
            string instanceName,
            Transform parent,
            Transform slotsParent,
            Vector3 startOrigin,
            Vector3 forward,
            float width,
            float length,
            SlotSpec[] slots,
            ref int totalPlatforms,
            ref int stageSlotCount)
        {
            Vector3 dir = FlattenDirection(forward);
            // 讓起點平台頂面貼齊 startOrigin.y（略低 0.05m 避免角色腳底嵌入）
            Vector3 center = new Vector3(startOrigin.x, startOrigin.y - PlatformThickness * 0.5f - 0.05f, startOrigin.z);

            GameObject go = InstantiatePlatform(prefab, instanceName, parent, center, dir);
            totalPlatforms++;

            AddFlatSlots(go.transform, slotsParent, slots, ref stageSlotCount);

            Vector3 topCenter = center + Vector3.up * (PlatformThickness * 0.5f);
            return new PlatformCursor
            {
                ExitTopCenter = topCenter + dir * (length * 0.5f),
                Forward = dir,
                HalfWidth = width * 0.5f,
                Length = length
            };
        }

        private static PlatformCursor PlaceNextFlatPlatform(
            GameObject prefab,
            string instanceName,
            Transform parent,
            Transform slotsParent,
            PlatformCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            float width,
            float length,
            JumpMetrics metrics,
            SlotSpec[] slots,
            ref int totalPlatforms,
            ref int stageSlotCount)
        {
            Vector3 nextDir = FlattenDirection(Quaternion.Euler(0f, turnYaw, 0f) * prev.Forward);
            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 0.8f, maxSafeGap);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 nextTopCenter = takeoffEdge
                                    + nextDir * (clampedGap + length * 0.5f)
                                    + Vector3.up * clampedDeltaY;
            Vector3 nextCenter = nextTopCenter - Vector3.up * (PlatformThickness * 0.5f);

            GameObject go = InstantiatePlatform(prefab, instanceName, parent, nextCenter, nextDir);
            totalPlatforms++;

            AddFlatSlots(go.transform, slotsParent, slots, ref stageSlotCount);

            return new PlatformCursor
            {
                ExitTopCenter = nextTopCenter + nextDir * (length * 0.5f),
                Forward = nextDir,
                HalfWidth = width * 0.5f,
                Length = length
            };
        }

        private static PlatformCursor PlaceNextRampPlatform(
            GameObject rampPrefab,
            string instanceName,
            Transform parent,
            Transform slotsParent,
            PlatformCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            JumpMetrics metrics,
            bool addMidRampSpikes,
            bool addRampMines,
            ref int totalPlatforms,
            ref int stageSlotCount)
        {
            Vector3 nextDir = FlattenDirection(Quaternion.Euler(0f, turnYaw, 0f) * prev.Forward);
            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 0.8f, maxSafeGap);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 entryTopPoint = takeoffEdge + nextDir * clampedGap + Vector3.up * clampedDeltaY;

            // 精準反推斜坡父物件中心位置：TrapRamp_LogSlope_5x16 子斜坡繞 X 軸旋轉 -15°
            Quaternion slopeRot = Quaternion.Euler(RampSlopeAngleX, 0f, 0f);
            Vector3 localBottomTopSurface = slopeRot * new Vector3(0f, PlatformThickness * 0.5f, -RampLength * 0.5f);
            Vector3 localTopTopSurface    = slopeRot * new Vector3(0f, PlatformThickness * 0.5f,  RampLength * 0.5f);

            Quaternion worldYawRot = Quaternion.LookRotation(nextDir, Vector3.up);
            Vector3 rampRootPos = entryTopPoint - (worldYawRot * localBottomTopSurface);

            GameObject go = InstantiatePlatform(rampPrefab, instanceName, parent, rampRootPos, nextDir);
            totalPlatforms++;

            // 在斜坡頂端建立 [SLOT_RollingLog_Top]（朝下坡方向旋轉 180°，直接對齊 RollingLogSpawner.forward）
            Vector3 logSpawnLocal = slopeRot * new Vector3(0f, PlatformThickness * 0.5f + 0.55f, RampLength * 0.5f - 1.2f);
            CreateWorldSlotMarker("[SLOT_RollingLog_Top]", go.transform, slotsParent, go.scene, logSpawnLocal, 180f);
            stageSlotCount++;

            if (addMidRampSpikes)
            {
                Vector3 midLocal = slopeRot * new Vector3(0f, PlatformThickness * 0.5f + 0.08f, 0f);
                CreateWorldSlotMarker("[SLOT_Spikes]", go.transform, slotsParent, go.scene, midLocal, 0f);
                stageSlotCount++;
            }

            if (addRampMines)
            {
                Vector3 lowMineLocal  = slopeRot * new Vector3(-1.1f, PlatformThickness * 0.5f + 0.08f, -2.8f);
                Vector3 highMineLocal = slopeRot * new Vector3( 1.1f, PlatformThickness * 0.5f + 0.08f,  2.2f);
                CreateWorldSlotMarker("[SLOT_Landmine]", go.transform, slotsParent, go.scene, lowMineLocal, 0f);
                CreateWorldSlotMarker("[SLOT_Landmine]", go.transform, slotsParent, go.scene, highMineLocal, 0f);
                stageSlotCount += 2;
            }

            Vector3 exitTopPoint = rampRootPos + (worldYawRot * localTopTopSurface);
            return new PlatformCursor
            {
                ExitTopCenter = exitTopPoint,
                Forward = nextDir,
                HalfWidth = RampWidth * 0.5f,
                Length = RampLength * Mathf.Cos(Mathf.Abs(RampSlopeAngleX) * Mathf.Deg2Rad)
            };
        }

        private static Vector3 ComputeTakeoffEdge(PlatformCursor prev, Vector3 nextDir, float turnYaw)
        {
            if (Mathf.Abs(Mathf.DeltaAngle(0f, turnYaw)) < 10f)
            {
                return prev.ExitTopCenter;
            }

            // 轉彎 90° 時：從上一座平台末端略微回縮並移到轉彎側邊緣，確保轉角乾淨且無模型穿插
            float cornerInset = Mathf.Min(2.0f, prev.Length * 0.25f);
            return prev.ExitTopCenter - prev.Forward * cornerInset + nextDir * prev.HalfWidth;
        }

        private static GameObject InstantiatePlatform(
            GameObject prefab,
            string instanceName,
            Transform parent,
            Vector3 worldPos,
            Vector3 worldForward)
        {
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            Undo.RegisterCreatedObjectUndo(go, $"Create {instanceName}");
            go.name = instanceName;
            go.transform.position = worldPos;
            go.transform.rotation = Quaternion.LookRotation(worldForward, Vector3.up);
            return go;
        }

        private static void AddFlatSlots(Transform platformTransform, Transform slotsParent, SlotSpec[] slots, ref int counter)
        {
            if (slots == null) return;
            for (int i = 0; i < slots.Length; i++)
            {
                Vector3 offsetFromCenter = new Vector3(
                    slots[i].LocalOffset.x,
                    PlatformThickness * 0.5f + slots[i].LocalOffset.y,
                    slots[i].LocalOffset.z);
                CreateWorldSlotMarker(slots[i].Name, platformTransform, slotsParent, platformTransform.gameObject.scene, offsetFromCenter, slots[i].LocalYaw);
                counter++;
            }
        }

        private static void CreateWorldSlotMarker(
            string slotName,
            Transform referencePlatform,
            Transform slotsParent,
            Scene targetScene,
            Vector3 offsetFromPlatformCenter,
            float localYaw)
        {
            // 以未受非等比縮放影響的座標系計算世界座標，並掛在 1:1:1 的 TrapSlots 群組下（方便直接把陷阱拖入不變形）
            Vector3 worldPos = referencePlatform.position
                               + referencePlatform.right * offsetFromPlatformCenter.x
                               + referencePlatform.up * offsetFromPlatformCenter.y
                               + referencePlatform.forward * offsetFromPlatformCenter.z;
            Quaternion worldRot = referencePlatform.rotation * Quaternion.Euler(0f, localYaw, 0f);

            GameObject slotGo = new GameObject(slotName);
            if (slotsParent != null)
            {
                slotGo.transform.SetParent(slotsParent, false);
            }
            else if (targetScene.IsValid())
            {
                SceneManager.MoveGameObjectToScene(slotGo, targetScene);
            }
            Undo.RegisterCreatedObjectUndo(slotGo, $"Create {slotName}");
            slotGo.transform.SetPositionAndRotation(worldPos, worldRot);
            slotGo.transform.localScale = Vector3.one;
        }

        private static Transform CreateStageGroup(string stageName, Transform parent)
        {
            GameObject go = new GameObject(stageName);
            Undo.RegisterCreatedObjectUndo(go, $"Create {stageName}");
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private static void RemoveExistingCourseRoot(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name == CourseRootName)
                {
                    Undo.DestroyObjectImmediate(root);
                }
            }
        }

        private static Vector3 ResolveStartOrigin(Scene scene, out string source)
        {
            if (Selection.activeGameObject != null && Selection.activeGameObject.scene == scene)
            {
                source = $"目前選取物件「{Selection.activeGameObject.name}」";
                return Selection.activeGameObject.transform.position;
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                PlayerRespawnHandler respawn = root.GetComponentInChildren<PlayerRespawnHandler>(true);
                if (respawn != null)
                {
                    source = $"場景角色「{respawn.gameObject.name}」";
                    return respawn.transform.position;
                }

                if (root.name == "Player_RagdollTest")
                {
                    source = "場景角色「Player_RagdollTest」";
                    return root.transform.position;
                }
            }

            source = "世界原點（未選取物件且場景中找不到 Player_RagdollTest）";
            return Vector3.zero;
        }

        private static Vector3 ResolveInsertDirection(GameObject selected)
        {
            // 若選取的是既有 Trap 平台，沿該平台正前方連續延伸
            if (selected.name.StartsWith("Trap", StringComparison.Ordinal) ||
                selected.name.StartsWith("Checkpoint_SafePad", StringComparison.Ordinal))
            {
                return FlattenDirection(selected.transform.forward);
            }

            // 否則優先採用目前 Scene View 攝影機的水平朝向，方便在 World_2KM 建築旁自由指定延伸方向
            if (SceneView.lastActiveSceneView != null && SceneView.lastActiveSceneView.camera != null)
            {
                return FlattenDirection(SceneView.lastActiveSceneView.camera.transform.forward);
            }

            return FlattenDirection(selected.transform.forward);
        }

        private static Bounds ComputeWorldBounds(GameObject target)
        {
            Collider[] colliders = target.GetComponentsInChildren<Collider>();
            bool hasBounds = false;
            Bounds bounds = new Bounds(target.transform.position, Vector3.one);

            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] == null || colliders[i].isTrigger) continue;
                if (!hasBounds)
                {
                    bounds = colliders[i].bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(colliders[i].bounds);
                }
            }

            if (hasBounds) return bounds;

            Renderer[] renderers = target.GetComponentsInChildren<Renderer>();
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                if (!hasBounds)
                {
                    bounds = renderers[i].bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderers[i].bounds);
                }
            }

            return bounds;
        }

        private static Vector3 FlattenDirection(Vector3 dir)
        {
            Vector3 flat = new Vector3(dir.x, 0f, dir.z);
            return flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector3.forward;
        }

        // =========================================================================
        // Scene 視窗陷阱提示點 Gizmo 球體與標籤繪製（無需掛載任何執行期腳本）
        // =========================================================================

        private static GUIStyle _slotLabelStyle;

        [DrawGizmo(GizmoType.NonSelected | GizmoType.Selected | GizmoType.Pickable)]
        private static void DrawTrapSlotGizmo(Transform t, GizmoType gizmoType)
        {
            if (t == null || !t.name.StartsWith("[SLOT_", StringComparison.Ordinal))
            {
                return;
            }

            Color color = GetSlotColor(t.name);
            bool isSelected = (gizmoType & GizmoType.Selected) != 0;
            float radius = isSelected ? 0.55f : 0.42f;
            Vector3 sphereCenter = t.position + Vector3.up * 0.45f;

            // 垂直標記線與高對比半透明球體
            Gizmos.color = color;
            Gizmos.DrawLine(t.position, sphereCenter);
            Gizmos.DrawWireSphere(sphereCenter, radius);

            Color fillColor = color;
            fillColor.a = isSelected ? 0.55f : 0.32f;
            Gizmos.color = fillColor;
            Gizmos.DrawSphere(sphereCenter, radius);

            // 方向箭頭（特別標示 RollingLog 下坡滾動方向與 Laser 朝向）
            if (t.name.Contains("RollingLog") || t.name.Contains("Laser"))
            {
                Vector3 fwd = t.forward;
                Vector3 arrowEnd = sphereCenter + fwd * 1.6f;
                Gizmos.color = color;
                Gizmos.DrawLine(sphereCenter, arrowEnd);
                Gizmos.DrawLine(arrowEnd, arrowEnd - fwd * 0.35f + t.right * 0.25f);
                Gizmos.DrawLine(arrowEnd, arrowEnd - fwd * 0.35f - t.right * 0.25f);
            }

            // 距離 Scene 攝影機 110m 內顯示清楚的 3D 浮動標籤
            Camera sceneCam = Camera.current;
            if (sceneCam != null && Vector3.SqrMagnitude(sceneCam.transform.position - sphereCenter) <= 110f * 110f)
            {
                if (_slotLabelStyle == null)
                {
                    _slotLabelStyle = new GUIStyle(EditorStyles.boldLabel)
                    {
                        alignment = TextAnchor.MiddleCenter,
                        fontSize = 11
                    };
                }

                _slotLabelStyle.normal.textColor = color;
                Handles.Label(sphereCenter + Vector3.up * 0.65f, t.name, _slotLabelStyle);
            }
        }

        private static Color GetSlotColor(string slotName)
        {
            if (slotName.Contains("Checkpoint")) return new Color(1.00f, 0.85f, 0.12f, 1f); // 金黃
            if (slotName.Contains("Finish"))     return new Color(0.20f, 0.80f, 1.00f, 1f); // 亮藍
            if (slotName.Contains("Start"))      return new Color(0.25f, 0.95f, 0.45f, 1f); // 亮綠
            if (slotName.Contains("Landmine"))   return new Color(1.00f, 0.22f, 0.22f, 1f); // 鮮紅
            if (slotName.Contains("Spikes"))     return new Color(1.00f, 0.55f, 0.12f, 1f); // 橘色
            if (slotName.Contains("RollingLog")) return new Color(0.85f, 0.55f, 0.25f, 1f); // 琥珀棕
            if (slotName.Contains("Laser"))      return new Color(1.00f, 0.20f, 0.85f, 1f); // 洋紅
            if (slotName.Contains("CrossWood"))  return new Color(0.75f, 0.95f, 0.20f, 1f); // 萊姆綠
            return Color.white;
        }
    }
}
