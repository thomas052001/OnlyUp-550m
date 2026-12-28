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
    public static class OnlyUpUISetupTool
    {
        private const float DefaultTargetHeight = 550f;
        private const string HudCanvasName = "OnlyUp_HUD_Canvas";

        [MenuItem("Tools/OnlyUp/Setup Or Fix Game UI")]
        public static void SetupOrFixGameUI()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[OnlyUpUISetupTool] 找不到有效的開啟中場景。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Setup Or Fix Game UI");
            int undoGroup = Undo.GetCurrentGroup();

            // 1. 尋找 Player_RagdollTest 與其 PlayerRespawnHandler，並確認 Tag 與 R 鍵重生熱鍵
            GameObject playerObj = FindActivePlayer(activeScene);
            PlayerRespawnHandler respawnHandler = playerObj != null ? playerObj.GetComponent<PlayerRespawnHandler>() : null;
            if (playerObj != null && !playerObj.CompareTag("Player"))
            {
                Undo.RecordObject(playerObj, "Fix Player Tag");
                playerObj.tag = "Player";
                EditorUtility.SetDirty(playerObj);
            }
            if (respawnHandler != null)
            {
                SerializedObject respawnSo = new SerializedObject(respawnHandler);
                SerializedProperty hotkeyProp = respawnSo.FindProperty("allowManualRespawnHotkey");
                if (hotkeyProp != null && !hotkeyProp.boolValue)
                {
                    hotkeyProp.boolValue = true;
                    respawnSo.ApplyModifiedProperties();
                    EditorUtility.SetDirty(respawnHandler);
                }
            }

            // 2. 統計場景內所有 CheckpointZone（含目前被 Chunk 串流停用的區塊），確認 Is Trigger 與 FinishZone 高度
            List<CheckpointZone> checkpoints = CollectComponentsInScene<CheckpointZone>(activeScene);
            int maxCheckpointOrder = 0;
            int fixedCheckpointTriggers = 0;
            for (int i = 0; i < checkpoints.Count; i++)
            {
                CheckpointZone cp = checkpoints[i];
                if (cp == null) continue;
                if (cp.CheckpointOrder > maxCheckpointOrder)
                {
                    maxCheckpointOrder = cp.CheckpointOrder;
                }
                Collider cpCol = cp.GetComponent<Collider>();
                if (cpCol != null && !cpCol.isTrigger)
                {
                    Undo.RecordObject(cpCol, "Set Checkpoint Collider IsTrigger");
                    cpCol.isTrigger = true;
                    EditorUtility.SetDirty(cpCol);
                    fixedCheckpointTriggers++;
                }
            }
            int totalCheckpoints = Mathf.Max(maxCheckpointOrder, checkpoints.Count);

            float targetHeight = DefaultTargetHeight;
            List<FinishZone> finishZones = CollectComponentsInScene<FinishZone>(activeScene);
            if (finishZones.Count > 0 && finishZones[0] != null)
            {
                float finishY = finishZones[0].transform.position.y;
                if (finishY >= 400f && finishY <= 700f)
                {
                    // 顯示簡潔整數（若接近 550m 則維持 550m，否則四捨五入至 10m）
                    targetHeight = Mathf.Abs(finishY - DefaultTargetHeight) <= 35f
                        ? DefaultTargetHeight
                        : Mathf.Round(finishY / 10f) * 10f;
                }
            }

            // 3. 找到或建立 OnlyUpHUD（優先掛在 OnlyUp_Manager 上）
            OnlyUpHUD hud = FindFirstComponentInScene<OnlyUpHUD>(activeScene);
            if (hud == null)
            {
                GameObject managerObj = FindGameObjectByName(activeScene, "OnlyUp_Manager");
                if (managerObj == null)
                {
                    managerObj = new GameObject("OnlyUp_Manager");
                    SceneManager.MoveGameObjectToScene(managerObj, activeScene);
                    Undo.RegisterCreatedObjectUndo(managerObj, "Create OnlyUp_Manager");
                }
                hud = Undo.AddComponent<OnlyUpHUD>(managerObj);
            }

            // 4. 移除舊的或重複的 OnlyUp_HUD_Canvas，先更新高度與存檔數預覽值再重建乾淨對齊的新 Canvas
            Undo.RecordObject(hud, "Update OnlyUpHUD Defaults");
            hud.summitHeight = targetHeight;
            hud.totalCheckpoints = totalCheckpoints;

            int removedOldCanvases = RemoveExistingHudCanvases(activeScene);
            // 建立於場景根階層（ScreenSpaceOverlay 標準配置，並自動套用 UI Layer）
            Canvas newCanvas = OnlyUpHUD.BuildOrReuseHudCanvas(hud, null);
            Undo.RegisterCreatedObjectUndo(newCanvas.gameObject, "Create OnlyUp_HUD_Canvas");

            // 5. 檢查場景內其他既有的 ScreenSpaceOverlay Canvas，統一修正 CanvasScaler 為 1920x1080 (Match=0.5)
            int fixedOtherScalers = FixOtherCanvasScalers(activeScene, newCanvas);

            // 6. 確保場景內僅有一個相容 New Input System 的 EventSystem
            string eventSystemStatus = EnsureSingleEventSystem(activeScene);

            // 7. 透過 SerializedObject 寫入所有綁定欄位（確保可儲存進場景）
            SerializedObject hudSo = new SerializedObject(hud);
            SetObjProp(hudSo, "playerTarget", playerObj != null ? playerObj.transform : null);
            SetObjProp(hudSo, "respawnHandler", respawnHandler);
            if (respawnHandler != null)
            {
                SetObjProp(hudSo, "checkpointSystem", null);
            }
            SetFloatProp(hudSo, "summitHeight", targetHeight);
            SetIntProp(hudSo, "totalCheckpoints", totalCheckpoints);
            SetObjProp(hudSo, "hudCanvas", hud.hudCanvas);
            SetObjProp(hudSo, "altitudeText", hud.altitudeText);
            SetObjProp(hudSo, "subStatsText", hud.subStatsText);
            SetObjProp(hudSo, "progressBarFill", hud.progressBarFill);
            SetObjProp(hudSo, "checkpointText", hud.checkpointText);
            SetObjProp(hudSo, "controlsHintText", hud.controlsHintText);
            SetObjProp(hudSo, "toastPanel", hud.toastPanel);
            SetObjProp(hudSo, "toastText", hud.toastText);
            hudSo.ApplyModifiedProperties();
            EditorUtility.SetDirty(hud);

            // 同步檢查 AltitudeAtmosphereController 的 summitHeight（避免仍停留在 2000m）
            AltitudeAtmosphereController atmosphere = FindFirstComponentInScene<AltitudeAtmosphereController>(activeScene);
            if (atmosphere != null)
            {
                SerializedObject atmSo = new SerializedObject(atmosphere);
                if (playerObj != null) SetObjProp(atmSo, "player", playerObj.transform);
                SetFloatProp(atmSo, "summitHeight", targetHeight);
                atmSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(atmosphere);
            }

            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = newCanvas.gameObject;
            EditorSceneManager.MarkSceneDirty(activeScene);

            var report = new StringBuilder();
            report.AppendLine($"[OnlyUpUISetupTool] 遊戲內 UI 檢查與修復完成（場景：{activeScene.name}）！");
            report.AppendLine($"  • 追蹤目標綁定：{(playerObj != null ? playerObj.name : "找不到玩家（執行時將自動搜尋）")}（PlayerRespawnHandler：{(respawnHandler != null ? "已綁定" : "未找到")}）");
            report.AppendLine($"  • 高度目標更新：已設為 {targetHeight:F0}m（取代舊版 2000m）");
            report.AppendLine($"  • 存檔點統計：偵測到 {totalCheckpoints} 個存檔環（含未啟用 Chunk；修正 IsTrigger {fixedCheckpointTriggers} 個）與 {finishZones.Count} 個 FinishRing");
            report.AppendLine($"  • HUD Canvas：已於場景根階層重建 {HudCanvasName}（UI Layer，Scale With Screen Size，1920x1080，Match = 0.5；清理舊 Canvas {removedOldCanvases} 個，修正其他 CanvasScaler {fixedOtherScalers} 個）");
            report.AppendLine("  • HUD 版面配置：左上（高度＋水平進度條）／右上（存檔點進度）／左下（常駐 R 鍵提示）／中上（存檔點＆通關彈出提示）");
            report.AppendLine($"  • EventSystem：{eventSystemStatus}");
            Debug.Log(report.ToString());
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

            List<ThirdPersonParkourController> parkours = CollectComponentsInScene<ThirdPersonParkourController>(scene);
            if (parkours.Count > 0 && parkours[0] != null) return parkours[0].gameObject;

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

        private static int RemoveExistingHudCanvases(Scene scene)
        {
            var targets = new List<GameObject>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.name == HudCanvasName)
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

        private static int FixOtherCanvasScalers(Scene scene, Canvas skipCanvas)
        {
            int fixedCount = 0;
            List<Canvas> canvases = CollectComponentsInScene<Canvas>(scene);
            for (int i = 0; i < canvases.Count; i++)
            {
                Canvas c = canvases[i];
                if (c == null || c == skipCanvas || !c.isRootCanvas) continue;
                if (c.renderMode == RenderMode.WorldSpace) continue;

                CanvasScaler scaler = c.GetComponent<CanvasScaler>();
                if (scaler == null) scaler = Undo.AddComponent<CanvasScaler>(c.gameObject);

                Undo.RecordObject(scaler, "Fix CanvasScaler");
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;
                EditorUtility.SetDirty(scaler);
                fixedCount++;
            }
            return fixedCount;
        }

        private static string EnsureSingleEventSystem(Scene scene)
        {
            List<EventSystem> systems = CollectComponentsInScene<EventSystem>(scene);
            if (systems.Count == 0)
            {
                GameObject esGo = new GameObject("EventSystem");
                SceneManager.MoveGameObjectToScene(esGo, scene);
                Undo.RegisterCreatedObjectUndo(esGo, "Create EventSystem");
                Undo.AddComponent<EventSystem>(esGo);
                Undo.AddComponent<InputSystemUIInputModule>(esGo);
                return "已自動建立 EventSystem（含 InputSystemUIInputModule）";
            }

            // 保留第一個，移除多餘重複的 EventSystem 避免衝突警告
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

            StandaloneInputModule oldModule = primary.GetComponent<StandaloneInputModule>();
            if (oldModule != null)
            {
                Undo.DestroyObjectImmediate(oldModule);
            }
            if (primary.GetComponent<InputSystemUIInputModule>() == null)
            {
                Undo.AddComponent<InputSystemUIInputModule>(primary.gameObject);
            }

            return removed > 0
                ? $"已保留主要 EventSystem（並清除 {removed} 個重複 EventSystem）"
                : "正常（單一 EventSystem，已確認相容 New Input System）";
        }

        private static void SetObjProp(SerializedObject so, string propName, Object value)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop != null) prop.objectReferenceValue = value;
        }

        private static void SetFloatProp(SerializedObject so, string propName, float value)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop != null) prop.floatValue = value;
        }

        private static void SetIntProp(SerializedObject so, string propName, int value)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop != null) prop.intValue = value;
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
            {
                list.AddRange(root.GetComponentsInChildren<T>(true));
            }
            return list;
        }
    }
}
