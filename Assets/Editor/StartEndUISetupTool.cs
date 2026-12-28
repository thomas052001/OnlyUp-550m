using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using ParkourTraps.Player;

namespace OnlyUp.EditorTools
{
    /// <summary>
    /// 一鍵建立「開始 UI」、「結束（通關結算）UI」與 GameFlowManager 狀態管理（標題：「PARKOUR TOWER 550M」）：
    /// 選單：Tools/UI/Setup Start And End UI
    /// - 嚴禁移動、旋轉、縮放或刪除任何現有平台、陷阱、User_Checkpoints 與 StartingPlaza_0m。
    /// - 不再自動生成 FinishGoal_550m（若場景內仍殘留舊版 FinishGoal_550m 將自動清除，同時保留結束 UI 與 GameFlowManager 測試邏輯）。
    /// - 沿用 OnlyUpHUD 同一套 Legacy UI.Text 與繁體中文字體機制，確保中英文字樣完整顯示無 □□□ 亂碼。
    /// - Canvas 採 Scale With Screen Size (1920x1080, Match=0.5)，相容 New Input System 的 EventSystem。
    /// - 完整支援 Undo（Ctrl + Z），不自動覆寫未存檔場景。
    /// </summary>
    public static class StartEndUISetupTool
    {
        private const string FlowCanvasName = "OnlyUp_StartEnd_Canvas";
        private const string FinishGoalName = "FinishGoal_550m";
        private const string GameTitleText = "PARKOUR TOWER 550M";
        private const string ProductNameText = "Parkour Tower 550M";

        [MenuItem("Tools/UI/Setup Start And End UI", priority = 20)]
        public static void SetupStartAndEndUI()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[StartEndUISetupTool] 找不到有效的開啟中場景。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Setup Start And End UI");
            int undoGroup = Undo.GetCurrentGroup();

            try
            {
                // 0. 同步確保 ProjectSettings 的 Product Name 為「Parkour Tower 550M」
                if (PlayerSettings.productName != ProductNameText)
                {
                    PlayerSettings.productName = ProductNameText;
                }

                // 1. 確保 EventSystem 單一且相容 New Input System（不影響任何平台與原有 HUD）
                string eventSystemStatus = EnsureSingleInputSystemEventSystem(activeScene);

                // 2. 取得或建立 OnlyUp_Manager 上的 GameFlowManager
                GameObject managerObj = FindGameObjectByName(activeScene, "OnlyUp_Manager");
                if (managerObj == null)
                {
                    managerObj = new GameObject("OnlyUp_Manager");
                    SceneManager.MoveGameObjectToScene(managerObj, activeScene);
                    Undo.RegisterCreatedObjectUndo(managerObj, "Create OnlyUp_Manager");
                }

                GameFlowManager flow = managerObj.GetComponent<GameFlowManager>();
                if (flow == null)
                {
                    flow = Undo.AddComponent<GameFlowManager>(managerObj);
                }

                // 3. 尋找既有玩家、起點、HUD、相機與串流元件（不破壞既有 OnlyUpHUD）
                GameObject playerObj = FindActivePlayer(activeScene);
                GameObject plazaObj = FindGameObjectByName(activeScene, "StartingPlaza_0m");
                OnlyUpHUD hud = FindFirstComponentInScene<OnlyUpHUD>(activeScene);
                ThirdPersonOrbitCamera orbitCam = FindFirstComponentInScene<ThirdPersonOrbitCamera>(activeScene);
                CheckpointDebugTeleporter debugTeleporter = FindFirstComponentInScene<CheckpointDebugTeleporter>(activeScene);
                HeightChunkStreamer chunkStreamer = FindFirstComponentInScene<HeightChunkStreamer>(activeScene);

                int totalCheckpoints = CountSceneCheckpoints(activeScene, hud);
                float targetSummit = hud != null && hud.summitHeight > 1f ? hud.summitHeight : 550f;

                // 4. 重建獨立的 Start / End UI Canvas（1920x1080 Scale With Screen Size，沿用 Legacy UI.Text）
                int removedOldFlowCanvases = RemoveExistingByName(activeScene, FlowCanvasName);
                FlowUiRefs uiRefs = BuildStartEndCanvas(activeScene, totalCheckpoints, targetSummit);
                Undo.RegisterCreatedObjectUndo(uiRefs.Canvas.gameObject, "Create OnlyUp_StartEnd_Canvas");

                // 5. 移除場景中既有的 FinishGoal_550m，且不再自動生成雙光環／光柱（保留結束 UI 與 GameFlowManager 測試邏輯）
                int removedOldGoals = RemoveExistingByName(activeScene, FinishGoalName);

                // 驗證系統字型狀態
                Font testFont = OnlyUpHUD.ResolveBestUiFont(24);
                bool hasTitleGlyphs = VerifyTitleCharacters(testFont, GameTitleText);
                string fontCheckStatus = testFont != null
                    ? $"{testFont.name}（字元檢查：{(hasTitleGlyphs ? "OK" : "請檢查字型")}）"
                    : "LegacyRuntime.ttf";

                // 6. 將所有參照與 UI 元件寫入 GameFlowManager（透過 SerializedObject 確保完整序列化存檔）
                SerializedObject flowSo = new SerializedObject(flow);
                SetObjProp(flowSo, "playerTarget", playerObj != null ? playerObj.transform : null);
                SetObjProp(flowSo, "startingPlaza", plazaObj != null ? plazaObj.transform : null);
                SetObjProp(flowSo, "hud", hud);
                SetObjProp(flowSo, "orbitCamera", orbitCam);
                SetObjProp(flowSo, "debugTeleporter", debugTeleporter);
                SetObjProp(flowSo, "chunkStreamer", chunkStreamer);

                SetObjProp(flowSo, "startEndCanvas", uiRefs.Canvas);
                SetObjProp(flowSo, "startScreenPanel", uiRefs.StartPanel);
                SetObjProp(flowSo, "startPlayButton", uiRefs.StartPlayButton);
                SetObjProp(flowSo, "startQuitButton", uiRefs.StartQuitButton);

                SetObjProp(flowSo, "endScreenPanel", uiRefs.EndPanel);
                SetObjProp(flowSo, "endCardCanvasGroup", uiRefs.EndCardCanvasGroup);
                SetObjProp(flowSo, "endTimeValueText", uiRefs.EndTimeValueText);
                SetObjProp(flowSo, "endBestRecordText", uiRefs.EndBestRecordText);
                SetObjProp(flowSo, "endNewRecordBadge", uiRefs.EndNewRecordBadge);
                SetObjProp(flowSo, "endHeightValueText", uiRefs.EndHeightValueText);
                SetObjProp(flowSo, "endCheckpointValueText", uiRefs.EndCheckpointValueText);
                SetObjProp(flowSo, "endFallsValueText", uiRefs.EndFallsValueText);
                SetObjProp(flowSo, "endReplayButton", uiRefs.EndReplayButton);
                SetObjProp(flowSo, "endTitleButton", uiRefs.EndTitleButton);
                SetObjProp(flowSo, "endQuitButton", uiRefs.EndQuitButton);
                flowSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(flow);

                EditorSceneManager.MarkSceneDirty(activeScene);
                Selection.activeGameObject = uiRefs.Canvas.gameObject;

                var report = new StringBuilder();
                report.AppendLine($"========== [StartEndUISetupTool] 開始／結束 UI 設定報告（場景：{activeScene.name}）==========");
                report.AppendLine($"  ★ 開始 UI 主標題：{GameTitleText} ｜ Product Name：{ProductNameText}");
                report.AppendLine($"  ★ GameFlowManager：已掛載於 {managerObj.name}（預設啟動為 StartScreen，完整保留既有 OnlyUpHUD 與結束 UI 測試邏輯）");
                report.AppendLine($"  ★ 開始／結束 Canvas：{FlowCanvasName}（Scale With Screen Size 1920x1080, Match=0.5；清理舊版 {removedOldFlowCanvases} 個）");
                report.AppendLine($"  ★ 終點物件 {FinishGoalName}：已停用自動生成，並從場景移除 {removedOldGoals} 個既有物件（嚴格零改動任何平台／陷阱／存檔點）");
                report.AppendLine($"  ★ 字型檢查：{fontCheckStatus}");
                report.AppendLine($"  ★ EventSystem：{eventSystemStatus}");
                report.AppendLine("  ▸ 測試與存檔步驟：");
                report.AppendLine("     1. 按 Ctrl + S 儲存場景與專案設定。");
                report.AppendLine($"     2. 進入 Play 模式預設顯示「{GameTitleText}」開始畫面，點「開始遊戲」開始計時與遊玩。");
                report.AppendLine("     3. 遊玩中在 Unity Editor 可按 F10（或在 OnlyUp_Manager -> GameFlowManager 右鍵點 Test Trigger Finish）隨時測試結束結算 UI。");
                report.AppendLine("=====================================================================================================");
                Debug.Log(report.ToString(), uiRefs.Canvas.gameObject);
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
                SceneView.RepaintAll();
            }
        }

        private struct FlowUiRefs
        {
            public Canvas Canvas;
            public GameObject StartPanel;
            public Button StartPlayButton;
            public Button StartQuitButton;

            public GameObject EndPanel;
            public CanvasGroup EndCardCanvasGroup;
            public Text EndTimeValueText;
            public Text EndBestRecordText;
            public GameObject EndNewRecordBadge;
            public Text EndHeightValueText;
            public Text EndCheckpointValueText;
            public Text EndFallsValueText;
            public Button EndReplayButton;
            public Button EndTitleButton;
            public Button EndQuitButton;
        }

        private static FlowUiRefs BuildStartEndCanvas(Scene scene, int totalCheckpoints, float summitHeight)
        {
            var refs = new FlowUiRefs();
            int uiLayer = ResolveUiLayer();
            Font editFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            GameObject canvasGo = new GameObject(FlowCanvasName);
            canvasGo.layer = uiLayer;
            SceneManager.MoveGameObjectToScene(canvasGo, scene);

            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.targetDisplay = 0;
            canvas.sortingOrder = 100;

            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();
            refs.Canvas = canvas;

            // 配色延續 OnlyUpHUD 的深海藍黑半透明＋霓虹青／金高對比風格
            Color scrimStart = new Color(0.03f, 0.05f, 0.10f, 0.40f);
            Color scrimEnd = new Color(0f, 0f, 0f, 0f);
            Color cardBg = new Color(0.05f, 0.08f, 0.14f, 0.84f);
            Color endCardBg = new Color(0.05f, 0.08f, 0.14f, 0.88f);
            Color statTileBg = new Color(0.09f, 0.14f, 0.22f, 0.88f);
            Color cyanAccent = new Color(0.24f, 0.84f, 1f, 0.95f);
            Color goldAccent = new Color(1f, 0.88f, 0.32f, 1f);

            // =========================================================================
            // 1. 開始 UI（StartScreen_Panel）
            // =========================================================================
            GameObject startPanel = CreateFullScreenPanel(canvasGo.transform, "StartScreen_Panel", scrimStart);
            refs.StartPanel = startPanel;

            GameObject startCard = CreateCard(startPanel.transform, "StartCard", new Vector2(0f, 26f), new Vector2(880f, 520f), cardBg, new Color(0.24f, 0.84f, 1f, 0.36f));

            // 頂部青色亮條
            CreateSolidRect(startCard.transform, "TopAccentBar",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 5f), cyanAccent);

            // 主標題：PARKOUR TOWER 550M
            Text mainTitle = CreateStyledText(startCard.transform, "TitleText", editFont, GameTitleText, 58, FontStyle.Bold, Color.white,
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -56f), new Vector2(-48f, 92f), addOutline: true);
            Outline titleOutline = mainTitle.GetComponent<Outline>();
            if (titleOutline != null)
            {
                titleOutline.effectColor = new Color(0.10f, 0.45f, 0.72f, 0.85f);
                titleOutline.effectDistance = new Vector2(2f, -2f);
            }

            // 副標題
            CreateStyledText(startCard.transform, "SubtitleText", editFont, "突破 550 公尺垂直極限", 26, FontStyle.Bold, new Color(0.68f, 0.92f, 1f, 0.96f),
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -158f), new Vector2(-80f, 40f), addOutline: false);

            // 細分隔線
            CreateSolidRect(startCard.transform, "Divider",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -214f), new Vector2(540f, 2f), new Color(0.24f, 0.84f, 1f, 0.32f));

            // 「開始遊戲」主按鈕
            refs.StartPlayButton = CreateActionButton(
                startCard.transform, "StartGame_Button", editFont, "開始遊戲", 30,
                new Vector2(0f, -296f), new Vector2(380f, 74f),
                normalColor: new Color(0.12f, 0.62f, 0.86f, 0.96f),
                hoverColor: new Color(0.24f, 0.82f, 1f, 1f),
                pressedColor: new Color(0.08f, 0.46f, 0.66f, 1f),
                textColor: Color.white);

            // 「離開遊戲」次按鈕
            refs.StartQuitButton = CreateActionButton(
                startCard.transform, "QuitGame_Button", editFont, "離開遊戲", 24,
                new Vector2(0f, -396f), new Vector2(380f, 60f),
                normalColor: new Color(0.14f, 0.19f, 0.28f, 0.92f),
                hoverColor: new Color(0.46f, 0.16f, 0.20f, 0.96f),
                pressedColor: new Color(0.30f, 0.10f, 0.14f, 1f),
                textColor: new Color(0.92f, 0.95f, 1f, 1f));

            // 底部操作說明列（沿用既有文案）
            GameObject controlsBar = CreateSolidRect(startPanel.transform, "BottomControlsBar",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 32f), new Vector2(920f, 54f), new Color(0.05f, 0.08f, 0.14f, 0.80f));
            Outline barOutline = controlsBar.AddComponent<Outline>();
            barOutline.effectColor = new Color(0.24f, 0.84f, 1f, 0.24f);
            barOutline.effectDistance = new Vector2(1f, -1f);

            CreateStyledText(controlsBar.transform, "ControlsHintText", editFont,
                "WASD 移動  |  Shift 衝刺  |  Space 跳躍  |  R 鍵：回到存檔點",
                20, FontStyle.Bold, new Color(0.92f, 0.96f, 1f, 0.96f),
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-32f, -8f), addOutline: false);

            // =========================================================================
            // 2. 結束 UI / 通關結算（EndScreen_Panel — 透明無全螢幕遮罩＋右側停靠卡片）
            // =========================================================================
            GameObject endPanel = CreateFullScreenPanel(canvasGo.transform, "EndScreen_Panel", scrimEnd);
            Image endBackdropImg = endPanel.GetComponent<Image>();
            if (endBackdropImg != null)
            {
                endBackdropImg.raycastTarget = false;
                endBackdropImg.enabled = false;
            }
            refs.EndPanel = endPanel;

            // 停靠於畫面右側（基準 1920x1080，寬度 520，右側邊距 60），把中央與左側完整留給跳舞角色
            GameObject endCard = CreateCard(endPanel.transform, "EndCard", new Vector2(-60f, 0f), new Vector2(520f, 700f), endCardBg, new Color(1f, 0.86f, 0.32f, 0.50f));
            RectTransform endCardRt = endCard.GetComponent<RectTransform>();
            endCardRt.anchorMin = new Vector2(1f, 0.5f);
            endCardRt.anchorMax = new Vector2(1f, 0.5f);
            endCardRt.pivot = new Vector2(1f, 0.5f);
            endCardRt.anchoredPosition = new Vector2(-60f, 0f);

            CanvasGroup endCardCg = endCard.AddComponent<CanvasGroup>();
            endCardCg.alpha = 1f;
            endCardCg.interactable = true;
            endCardCg.blocksRaycasts = true;
            endCardCg.ignoreParentGroups = false;
            refs.EndCardCanvasGroup = endCardCg;

            // 頂部金色亮條
            CreateSolidRect(endCard.transform, "TopVictoryBar",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 6f), goldAccent);

            // 標題：恭喜通關！
            CreateStyledText(endCard.transform, "VictoryTitleText", editFont, "恭喜通關！", 48, FontStyle.Bold, goldAccent,
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -28f), new Vector2(-40f, 64f), addOutline: true);

            // 新紀錄徽章（刷新 PlayerPrefs 歷史最佳時顯示）
            GameObject newRecordBadge = CreateSolidRect(endCard.transform, "NewRecordBadge",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -98f), new Vector2(210f, 34f), new Color(0.86f, 0.56f, 0.06f, 0.95f));
            CreateStyledText(newRecordBadge.transform, "NewRecordBadgeText", editFont, "★ 新紀錄！ ★", 19, FontStyle.Bold, Color.white,
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero, addOutline: false);
            newRecordBadge.SetActive(false);
            refs.EndNewRecordBadge = newRecordBadge;

            // 側邊結算數據面板（上：通關時間全寬；中：最終高度＋存檔點雙欄；下：跌落／倒地次數全寬）
            // 通關時間 + 歷史最佳比較
            GameObject timeTile = CreateStatTile(endCard.transform, "StatTile_ClearTime", new Vector2(0f, -206f), new Vector2(464f, 126f), statTileBg);
            CreateStyledText(timeTile.transform, "Label", editFont, "通關時間", 18, FontStyle.Bold, new Color(0.68f, 0.86f, 0.96f, 0.95f),
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -10f), new Vector2(-24f, 26f), addOutline: false);
            refs.EndTimeValueText = CreateStyledText(timeTile.transform, "TimeValueText", editFont, "00:00", 40, FontStyle.Bold, Color.white,
                TextAnchor.MiddleCenter, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 3f), new Vector2(-24f, 48f), addOutline: false);
            refs.EndBestRecordText = CreateStyledText(timeTile.transform, "BestRecordText", editFont, "歷史最佳：--:--", 17, FontStyle.Bold, new Color(0.75f, 0.84f, 0.94f, 1f),
                TextAnchor.MiddleCenter, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 10f), new Vector2(-24f, 26f), addOutline: false);

            // 最終高度（左欄）
            GameObject heightTile = CreateStatTile(endCard.transform, "StatTile_FinalHeight", new Vector2(-120f, -340f), new Vector2(224f, 114f), statTileBg);
            CreateStyledText(heightTile.transform, "Label", editFont, "最終高度", 18, FontStyle.Bold, new Color(0.68f, 0.86f, 0.96f, 0.95f),
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -12f), new Vector2(-20f, 26f), addOutline: false);
            refs.EndHeightValueText = CreateStyledText(heightTile.transform, "HeightValueText", editFont, $"{Mathf.RoundToInt(summitHeight)}m", 38, FontStyle.Bold, cyanAccent,
                TextAnchor.MiddleCenter, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -12f), new Vector2(-20f, 52f), addOutline: false);

            // 存檔點（右欄）
            GameObject cpTile = CreateStatTile(endCard.transform, "StatTile_Checkpoints", new Vector2(120f, -340f), new Vector2(224f, 114f), statTileBg);
            CreateStyledText(cpTile.transform, "Label", editFont, "存檔點", 18, FontStyle.Bold, new Color(0.68f, 0.86f, 0.96f, 0.95f),
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -12f), new Vector2(-20f, 26f), addOutline: false);
            refs.EndCheckpointValueText = CreateStyledText(cpTile.transform, "CheckpointValueText", editFont, $"0 / {Mathf.Max(1, totalCheckpoints)}", 38, FontStyle.Bold, goldAccent,
                TextAnchor.MiddleCenter, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -12f), new Vector2(-20f, 52f), addOutline: false);

            // 跌落／倒地次數（全寬）
            GameObject fallsTile = CreateStatTile(endCard.transform, "StatTile_Falls", new Vector2(0f, -459f), new Vector2(464f, 96f), statTileBg);
            CreateStyledText(fallsTile.transform, "Label", editFont, "跌落／倒地次數", 18, FontStyle.Bold, new Color(0.68f, 0.86f, 0.96f, 0.95f),
                TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -10f), new Vector2(-24f, 26f), addOutline: false);
            refs.EndFallsValueText = CreateStyledText(fallsTile.transform, "FallsValueText", editFont, "0 次", 36, FontStyle.Bold, new Color(1f, 0.62f, 0.45f, 1f),
                TextAnchor.MiddleCenter, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -12f), new Vector2(-24f, 44f), addOutline: false);

            // 結算按鈕區（上：再玩一次主按鈕全寬；下：回到標題／離開遊戲雙欄）
            refs.EndReplayButton = CreateActionButton(
                endCard.transform, "Replay_Button", editFont, "再玩一次", 25,
                new Vector2(0f, -562f), new Vector2(464f, 62f),
                normalColor: new Color(0.12f, 0.62f, 0.86f, 0.96f),
                hoverColor: new Color(0.24f, 0.82f, 1f, 1f),
                pressedColor: new Color(0.08f, 0.46f, 0.66f, 1f),
                textColor: Color.white);

            refs.EndTitleButton = CreateActionButton(
                endCard.transform, "ReturnTitle_Button", editFont, "回到標題", 23,
                new Vector2(-120f, -636f), new Vector2(224f, 58f),
                normalColor: new Color(0.16f, 0.24f, 0.36f, 0.95f),
                hoverColor: new Color(0.24f, 0.36f, 0.54f, 1f),
                pressedColor: new Color(0.11f, 0.17f, 0.26f, 1f),
                textColor: Color.white);

            refs.EndQuitButton = CreateActionButton(
                endCard.transform, "EndQuit_Button", editFont, "離開遊戲", 23,
                new Vector2(120f, -636f), new Vector2(224f, 58f),
                normalColor: new Color(0.20f, 0.18f, 0.24f, 0.94f),
                hoverColor: new Color(0.50f, 0.16f, 0.20f, 0.98f),
                pressedColor: new Color(0.32f, 0.10f, 0.14f, 1f),
                textColor: new Color(0.95f, 0.95f, 0.98f, 1f));

            // 預設顯示開始畫面、隱藏結束畫面
            startPanel.SetActive(true);
            endPanel.SetActive(false);

            SetLayerRecursively(canvasGo, uiLayer);
            return refs;
        }

        private static GameObject CreateFullScreenPanel(Transform parent, string name, Color bgColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Image img = go.AddComponent<Image>();
            img.color = bgColor;
            img.raycastTarget = true;
            return go;
        }

        private static GameObject CreateCard(Transform parent, string name, Vector2 anchoredPos, Vector2 size, Color bgColor, Color borderColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = bgColor;
            img.raycastTarget = true;

            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = borderColor;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            return go;
        }

        private static GameObject CreateStatTile(Transform parent, string name, Vector2 anchoredPosFromTopCenter, Vector2 size, Color bgColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPosFromTopCenter;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = bgColor;
            img.raycastTarget = false;

            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(1f, 1f, 1f, 0.12f);
            outline.effectDistance = new Vector2(1f, -1f);
            return go;
        }

        private static GameObject CreateSolidRect(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size,
            Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return go;
        }

        private static Text CreateStyledText(
            Transform parent,
            string name,
            Font font,
            string content,
            int fontSize,
            FontStyle style,
            Color color,
            TextAnchor align,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size,
            bool addOutline)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Text txt = go.AddComponent<Text>();
            txt.font = font;
            txt.text = content;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = align;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;

            Shadow shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(1.8f, -1.8f);

            if (addOutline)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = new Color(0f, 0f, 0f, 0.72f);
                outline.effectDistance = new Vector2(1.5f, -1.5f);
            }

            return txt;
        }

        private static Button CreateActionButton(
            Transform parent,
            string name,
            Font font,
            string label,
            int fontSize,
            Vector2 anchoredPosFromTopCenter,
            Vector2 size,
            Color normalColor,
            Color hoverColor,
            Color pressedColor,
            Color textColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPosFromTopCenter;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = Color.white;
            img.raycastTarget = true;

            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(1f, 1f, 1f, 0.25f);
            outline.effectDistance = new Vector2(1f, -1f);

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock cb = btn.colors;
            cb.normalColor = normalColor;
            cb.highlightedColor = hoverColor;
            cb.selectedColor = hoverColor;
            cb.pressedColor = pressedColor;
            cb.disabledColor = new Color(0.25f, 0.25f, 0.28f, 0.6f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.08f;
            btn.colors = cb;

            CreateStyledText(go.transform, "Label", font, label, fontSize, FontStyle.Bold, textColor,
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-16f, -8f), addOutline: false);

            return btn;
        }

        private static bool VerifyTitleCharacters(Font font, string title)
        {
            if (font == null || string.IsNullOrEmpty(title)) return false;
            font.RequestCharactersInTexture(title, 32, FontStyle.Bold);
            for (int i = 0; i < title.Length; i++)
            {
                char ch = title[i];
                if (char.IsWhiteSpace(ch)) continue;
                if (!font.HasCharacter(ch)) return false;
            }
            return true;
        }

        private static int CountSceneCheckpoints(Scene scene, OnlyUpHUD hud)
        {
            List<CheckpointZone> zones = CollectComponentsInScene<CheckpointZone>(scene);
            int maxOrder = 0;
            for (int i = 0; i < zones.Count; i++)
            {
                if (zones[i] != null && zones[i].CheckpointOrder > maxOrder)
                {
                    maxOrder = zones[i].CheckpointOrder;
                }
            }
            int count = Mathf.Max(maxOrder, zones.Count);
            if (count <= 0 && hud != null && hud.totalCheckpoints > 0) count = hud.totalCheckpoints;
            return count > 0 ? count : 6;
        }

        private static string EnsureSingleInputSystemEventSystem(Scene scene)
        {
            List<EventSystem> systems = CollectComponentsInScene<EventSystem>(scene);
            if (systems.Count == 0)
            {
                GameObject esGo = new GameObject("EventSystem");
                SceneManager.MoveGameObjectToScene(esGo, scene);
                Undo.RegisterCreatedObjectUndo(esGo, "Create EventSystem");
                Undo.AddComponent<EventSystem>(esGo);
                Undo.AddComponent<InputSystemUIInputModule>(esGo);
                return "已自動建立 EventSystem（InputSystemUIInputModule）";
            }

            EventSystem primary = systems[0];
            int removed = 0;
            for (int i = 1; i < systems.Count; i++)
            {
                if (systems[i] != null)
                {
                    Undo.DestroyObjectImmediate(systems[i].gameObject);
                    removed++;
                }
            }

            StandaloneInputModule legacy = primary.GetComponent<StandaloneInputModule>();
            if (legacy != null)
            {
                Undo.DestroyObjectImmediate(legacy);
            }
            if (primary.GetComponent<InputSystemUIInputModule>() == null)
            {
                Undo.AddComponent<InputSystemUIInputModule>(primary.gameObject);
            }

            return removed > 0
                ? $"已保留主要 EventSystem（並清除 {removed} 個重複項目，確認相容 New Input System）"
                : "正常（單一 EventSystem，已啟用 InputSystemUIInputModule 相容滑鼠 Hover 與點擊）";
        }

        private static int RemoveExistingByName(Scene scene, string targetName)
        {
            var targets = new List<GameObject>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.name == targetName)
                    {
                        targets.Add(tr.gameObject);
                    }
                }
            }

            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i] != null)
                {
                    Undo.DestroyObjectImmediate(targets[i]);
                }
            }
            return targets.Count;
        }

        private static GameObject FindActivePlayer(Scene scene)
        {
            List<PlayerRespawnHandler> handlers = CollectComponentsInScene<PlayerRespawnHandler>(scene);
            for (int i = 0; i < handlers.Count; i++)
            {
                if (handlers[i] != null && handlers[i].gameObject.activeInHierarchy)
                {
                    return handlers[i].gameObject;
                }
            }
            if (handlers.Count > 0 && handlers[0] != null) return handlers[0].gameObject;

            GameObject byName = FindGameObjectByName(scene, "Player_RagdollTest");
            if (byName != null) return byName;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.gameObject.activeInHierarchy && tr.CompareTag("Player"))
                    {
                        return tr.gameObject;
                    }
                }
            }
            return null;
        }

        private static GameObject FindRootObjectByName(Scene scene, string name)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root != null && root.name == name) return root;
            }
            return null;
        }

        private static GameObject FindGameObjectByName(Scene scene, string name)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.name == name) return tr.gameObject;
                }
            }
            return null;
        }

        private static T FindFirstComponentInScene<T>(Scene scene) where T : Component
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                T comp = root.GetComponentInChildren<T>(true);
                if (comp != null) return comp;
            }
            return null;
        }

        private static List<T> CollectComponentsInScene<T>(Scene scene) where T : Component
        {
            var list = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                list.AddRange(root.GetComponentsInChildren<T>(true));
            }
            return list;
        }

        private static int ResolveUiLayer()
        {
            int uiLayer = LayerMask.NameToLayer("UI");
            return uiLayer >= 0 ? uiLayer : 5;
        }

        private static void SetLayerRecursively(GameObject obj, int layer)
        {
            if (obj == null) return;
            obj.layer = layer;
            Transform tr = obj.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                SetLayerRecursively(tr.GetChild(i).gameObject, layer);
            }
        }

        private static void SetObjProp(SerializedObject so, string propName, UnityEngine.Object value)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop != null) prop.objectReferenceValue = value;
        }
    }
}
