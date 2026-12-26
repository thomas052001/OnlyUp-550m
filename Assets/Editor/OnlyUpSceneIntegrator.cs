using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using ParkourTraps.Player;

namespace OnlyUp.EditorTools
{
    public static class OnlyUpSceneIntegrator
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/Player_RagdollTest.prefab";
        private const string VolumeProfilePath = "Assets/Settings/SampleSceneProfile.asset";
        private const string ManagerObjectName = "OnlyUp_Manager";

        [MenuItem("Tools/OnlyUp/Integrate Player And Bloom")]
        public static void IntegratePlayerAndBloom()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[OnlyUpSceneIntegrator] 找不到有效的開啟中場景，無法執行整合。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Integrate Player And Bloom");
            int undoGroup = Undo.GetCurrentGroup();

            var report = new StringBuilder();
            report.AppendLine($"[OnlyUpSceneIntegrator] 場景「{activeScene.name}」整合完成：");

            // 預先找出舊版 Player / PlayerRig，以便取得出生點位置與後續停用
            List<GameObject> originalPlayers = FindOriginalPlayers(activeScene);
            Vector3 spawnPos = new Vector3(0f, 0.2f, 0f);
            Quaternion spawnRot = Quaternion.identity;
            if (originalPlayers.Count > 0)
            {
                spawnPos = originalPlayers[0].transform.position;
                spawnRot = originalPlayers[0].transform.rotation;
            }

            // a. 尋找或生成 Player_RagdollTest，並確保 Tag 為 Player
            GameObject playerObj = FindPlayerRagdoll(activeScene);
            if (playerObj == null)
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
                if (prefab == null)
                {
                    Debug.LogError($"[OnlyUpSceneIntegrator] 找不到角色 Prefab：{PlayerPrefabPath}");
                    return;
                }

                playerObj = (GameObject)PrefabUtility.InstantiatePrefab(prefab, activeScene);
                Undo.RegisterCreatedObjectUndo(playerObj, "Instantiate Player_RagdollTest");
                playerObj.transform.SetPositionAndRotation(spawnPos, spawnRot);
                report.AppendLine($"  • [角色] 已從 Prefab 生成 {playerObj.name} 於 {spawnPos}");
            }
            else
            {
                if (!playerObj.activeSelf)
                {
                    Undo.RecordObject(playerObj, "Enable Player_RagdollTest");
                    playerObj.SetActive(true);
                }
                report.AppendLine($"  • [角色] 已沿用場景內既有的 {playerObj.name}");
            }

            if (!playerObj.CompareTag("Player"))
            {
                Undo.RecordObject(playerObj, "Set Player Tag");
                playerObj.tag = "Player";
                EditorUtility.SetDirty(playerObj);
                report.AppendLine("  • [Tag] 已將 Player_RagdollTest 的 Tag 設為 Player");
            }
            else
            {
                report.AppendLine("  • [Tag] Player_RagdollTest 的 Tag 已為 Player");
            }

            // b. 停用原本的 Player / PlayerRig，並處理多餘相機與 AudioListener 衝突
            int disabledOldPlayers = 0;
            for (int i = 0; i < originalPlayers.Count; i++)
            {
                GameObject oldPlayer = originalPlayers[i];
                if (oldPlayer == null || oldPlayer == playerObj || oldPlayer.transform.IsChildOf(playerObj.transform))
                {
                    continue;
                }

                if (oldPlayer.activeSelf)
                {
                    Undo.RecordObject(oldPlayer, "Disable Original Player");
                    oldPlayer.SetActive(false);
                    EditorUtility.SetDirty(oldPlayer);
                    disabledOldPlayers++;
                }
            }
            report.AppendLine(disabledOldPlayers > 0
                ? $"  • [舊角色] 已停用 {disabledOldPlayers} 個原場景角色物件"
                : "  • [舊角色] 無需要停用的原場景角色物件");

            Camera activeCamera = ResolveAndDeduplicateCameras(activeScene, playerObj, report);

            // 若 Player_RagdollTest 的 ThirdPersonParkourController 尚未綁定相機，順便連到目前啟用相機
            if (activeCamera != null)
            {
                ThirdPersonParkourController parkourCtrl = playerObj.GetComponent<ThirdPersonParkourController>();
                if (parkourCtrl != null)
                {
                    SerializedObject parkourSo = new SerializedObject(parkourCtrl);
                    SerializedProperty camProp = parkourSo.FindProperty("cameraTransform");
                    if (camProp != null && camProp.objectReferenceValue != activeCamera.transform)
                    {
                        camProp.objectReferenceValue = activeCamera.transform;
                        parkourSo.ApplyModifiedProperties();
                        EditorUtility.SetDirty(parkourCtrl);
                    }
                }
            }

            // c. 指派 OnlyUp_Manager 底下 HeightChunkStreamer 與 AltitudeAtmosphereController 的 player 欄位
            WireManagerReferences(activeScene, playerObj.transform, activeCamera, report);

            // d. 開啟目前啟用相機的 URP Post Processing
            if (activeCamera != null)
            {
                UniversalAdditionalCameraData camData = activeCamera.GetComponent<UniversalAdditionalCameraData>();
                if (camData == null)
                {
                    camData = Undo.AddComponent<UniversalAdditionalCameraData>(activeCamera.gameObject);
                }

                if (!camData.renderPostProcessing)
                {
                    Undo.RecordObject(camData, "Enable Camera Post Processing");
                    camData.renderPostProcessing = true;
                    EditorUtility.SetDirty(camData);
                    report.AppendLine($"  • [Post Processing] 已為相機「{activeCamera.name}」開啟 Render Post Processing");
                }
                else
                {
                    report.AppendLine($"  • [Post Processing] 相機「{activeCamera.name}」已開啟 Render Post Processing");
                }
            }
            else
            {
                Debug.LogWarning("[OnlyUpSceneIntegrator] 場景中找不到任何啟用中的 Camera，無法設定 Post Processing。");
            }

            // e. 確認或建立 Global Volume 並掛載 SampleSceneProfile.asset
            EnsureGlobalVolume(activeScene, report);

            Undo.CollapseUndoOperations(undoGroup);
            EditorSceneManager.MarkSceneDirty(activeScene);
            Debug.Log(report.ToString());
        }

        private static GameObject FindPlayerRagdoll(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                PlayerRespawnHandler respawn = root.GetComponentInChildren<PlayerRespawnHandler>(true);
                if (respawn != null) return respawn.gameObject;

                ThirdPersonParkourController parkour = root.GetComponentInChildren<ThirdPersonParkourController>(true);
                if (parkour != null) return parkour.gameObject;
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Transform found = FindTransformByName(root.transform, "Player_RagdollTest");
                if (found != null) return found.gameObject;
            }

            return null;
        }

        private static List<GameObject> FindOriginalPlayers(Scene scene)
        {
            var results = new List<GameObject>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (OnlyUpPlayerController ctrl in root.GetComponentsInChildren<OnlyUpPlayerController>(true))
                {
                    if (!results.Contains(ctrl.gameObject)) results.Add(ctrl.gameObject);
                }

                foreach (PlayerCheckpointSystem cp in root.GetComponentsInChildren<PlayerCheckpointSystem>(true))
                {
                    if (!results.Contains(cp.gameObject)) results.Add(cp.gameObject);
                }

                if ((root.name == "Player" || root.name == "PlayerRig") &&
                    root.GetComponent<PlayerRespawnHandler>() == null &&
                    root.GetComponent<ThirdPersonParkourController>() == null &&
                    !results.Contains(root))
                {
                    results.Add(root);
                }
            }
            return results;
        }

        private static Camera ResolveAndDeduplicateCameras(Scene scene, GameObject playerObj, StringBuilder report)
        {
            Camera[] playerCameras = playerObj.GetComponentsInChildren<Camera>(true);
            List<Camera> sceneCameras = CollectComponentsInScene<Camera>(scene);

            Camera chosenCamera = null;

            if (playerCameras.Length > 0)
            {
                // Player_RagdollTest 內部自帶相機：啟用它並停用所有外部相機
                chosenCamera = playerCameras[0];
                if (!chosenCamera.gameObject.activeSelf)
                {
                    Undo.RecordObject(chosenCamera.gameObject, "Enable Player Camera");
                    chosenCamera.gameObject.SetActive(true);
                }
                if (!chosenCamera.enabled)
                {
                    Undo.RecordObject(chosenCamera, "Enable Player Camera Component");
                    chosenCamera.enabled = true;
                }

                int disabledCount = 0;
                for (int i = 0; i < sceneCameras.Count; i++)
                {
                    Camera cam = sceneCameras[i];
                    if (cam == null || cam == chosenCamera || cam.transform.IsChildOf(playerObj.transform))
                    {
                        continue;
                    }

                    if (cam.gameObject.activeSelf)
                    {
                        Undo.RecordObject(cam.gameObject, "Disable Extra Main Camera");
                        cam.gameObject.SetActive(false);
                        EditorUtility.SetDirty(cam.gameObject);
                        disabledCount++;
                    }
                }

                report.AppendLine($"  • [相機] 使用 Player_RagdollTest 內部相機「{chosenCamera.name}」，已停用 {disabledCount} 個多餘外部相機");
            }
            else
            {
                // Player_RagdollTest 本身不含相機：保留 1 顆主要 Main Camera 並將其追蹤目標改指向 Player_RagdollTest，停用其他重複相機
                for (int i = 0; i < sceneCameras.Count; i++)
                {
                    Camera cam = sceneCameras[i];
                    if (cam != null && cam.gameObject.activeInHierarchy && (cam.CompareTag("MainCamera") || cam.name == "Main Camera"))
                    {
                        chosenCamera = cam;
                        break;
                    }
                }

                if (chosenCamera == null)
                {
                    for (int i = 0; i < sceneCameras.Count; i++)
                    {
                        if (sceneCameras[i] != null)
                        {
                            chosenCamera = sceneCameras[i];
                            break;
                        }
                    }
                }

                if (chosenCamera != null)
                {
                    if (!chosenCamera.gameObject.activeSelf)
                    {
                        Undo.RecordObject(chosenCamera.gameObject, "Enable Primary Camera");
                        chosenCamera.gameObject.SetActive(true);
                    }

                    ThirdPersonOrbitCamera orbit = chosenCamera.GetComponent<ThirdPersonOrbitCamera>();
                    if (orbit != null)
                    {
                        SerializedObject orbitSo = new SerializedObject(orbit);
                        SerializedProperty targetProp = orbitSo.FindProperty("target");
                        if (targetProp != null)
                        {
                            targetProp.objectReferenceValue = playerObj.transform;
                            orbitSo.ApplyModifiedProperties();
                            EditorUtility.SetDirty(orbit);
                        }
                    }

                    int disabledCount = 0;
                    for (int i = 0; i < sceneCameras.Count; i++)
                    {
                        Camera cam = sceneCameras[i];
                        if (cam == null || cam == chosenCamera)
                        {
                            continue;
                        }

                        if (cam.gameObject.activeSelf)
                        {
                            Undo.RecordObject(cam.gameObject, "Disable Duplicate Camera");
                            cam.gameObject.SetActive(false);
                            EditorUtility.SetDirty(cam.gameObject);
                            disabledCount++;
                        }
                    }

                    report.AppendLine($"  • [相機] Player_RagdollTest 未內建相機，保留「{chosenCamera.name}」並將追蹤目標指向新角色（已停用 {disabledCount} 個多餘相機）");
                }
            }

            // 確保場景內不會有多餘的 AudioListener 同時啟用
            List<AudioListener> listeners = CollectComponentsInScene<AudioListener>(scene);
            AudioListener primaryListener = chosenCamera != null ? chosenCamera.GetComponent<AudioListener>() : null;
            int disabledListeners = 0;
            for (int i = 0; i < listeners.Count; i++)
            {
                AudioListener listener = listeners[i];
                if (listener == null || !listener.gameObject.activeInHierarchy || !listener.enabled)
                {
                    continue;
                }

                if (primaryListener == null)
                {
                    primaryListener = listener;
                    continue;
                }

                if (listener != primaryListener)
                {
                    Undo.RecordObject(listener, "Disable Duplicate AudioListener");
                    listener.enabled = false;
                    EditorUtility.SetDirty(listener);
                    disabledListeners++;
                }
            }
            if (disabledListeners > 0)
            {
                report.AppendLine($"  • [AudioListener] 已停用 {disabledListeners} 個重複的 AudioListener");
            }

            return chosenCamera;
        }

        private static void WireManagerReferences(Scene scene, Transform playerTransform, Camera activeCamera, StringBuilder report)
        {
            GameObject managerGo = null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Transform found = FindTransformByName(root.transform, ManagerObjectName);
                if (found != null)
                {
                    managerGo = found.gameObject;
                    break;
                }
            }

            HeightChunkStreamer streamer = managerGo != null
                ? managerGo.GetComponentInChildren<HeightChunkStreamer>(true)
                : FindFirstComponentInScene<HeightChunkStreamer>(scene);

            AltitudeAtmosphereController atmosphere = managerGo != null
                ? managerGo.GetComponentInChildren<AltitudeAtmosphereController>(true)
                : FindFirstComponentInScene<AltitudeAtmosphereController>(scene);

            if (streamer != null)
            {
                SerializedObject so = new SerializedObject(streamer);
                SerializedProperty playerProp = so.FindProperty("player");
                if (playerProp != null)
                {
                    playerProp.objectReferenceValue = playerTransform;
                    so.ApplyModifiedProperties();
                    EditorUtility.SetDirty(streamer);
                    report.AppendLine($"  • [HeightChunkStreamer] 已將 {streamer.gameObject.name} 的 player 指派為 {playerTransform.name}");
                }
            }
            else
            {
                Debug.LogWarning("[OnlyUpSceneIntegrator] 場景中找不到 HeightChunkStreamer 組件。");
            }

            if (atmosphere != null)
            {
                SerializedObject so = new SerializedObject(atmosphere);
                SerializedProperty playerProp = so.FindProperty("player");
                if (playerProp != null)
                {
                    playerProp.objectReferenceValue = playerTransform;
                }

                if (activeCamera != null)
                {
                    SerializedProperty camProp = so.FindProperty("mainCamera");
                    if (camProp != null)
                    {
                        camProp.objectReferenceValue = activeCamera;
                    }
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(atmosphere);
                report.AppendLine($"  • [AltitudeAtmosphereController] 已將 {atmosphere.gameObject.name} 的 player 指派為 {playerTransform.name}");
            }
            else
            {
                Debug.LogWarning("[OnlyUpSceneIntegrator] 場景中找不到 AltitudeAtmosphereController 組件。");
            }
        }

        private static void EnsureGlobalVolume(Scene scene, StringBuilder report)
        {
            List<Volume> volumes = CollectComponentsInScene<Volume>(scene);
            Volume globalVolume = null;
            for (int i = 0; i < volumes.Count; i++)
            {
                if (volumes[i] != null && volumes[i].isGlobal)
                {
                    globalVolume = volumes[i];
                    break;
                }
            }

            VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);

            if (globalVolume == null)
            {
                GameObject volumeGo = new GameObject("Global Volume");
                SceneManager.MoveGameObjectToScene(volumeGo, scene);
                Undo.RegisterCreatedObjectUndo(volumeGo, "Create Global Volume");

                globalVolume = Undo.AddComponent<Volume>(volumeGo);
                globalVolume.isGlobal = true;
                if (profile != null)
                {
                    globalVolume.sharedProfile = profile;
                }
                else
                {
                    Debug.LogWarning($"[OnlyUpSceneIntegrator] 找不到 VolumeProfile：{VolumeProfilePath}");
                }

                EditorUtility.SetDirty(globalVolume);
                report.AppendLine(profile != null
                    ? $"  • [Global Volume] 已自動建立 Global Volume 並掛載 {VolumeProfilePath}"
                    : "  • [Global Volume] 已自動建立 Global Volume（但找不到 SampleSceneProfile.asset）");
            }
            else
            {
                if (!globalVolume.gameObject.activeSelf)
                {
                    Undo.RecordObject(globalVolume.gameObject, "Enable Global Volume");
                    globalVolume.gameObject.SetActive(true);
                }

                if (globalVolume.sharedProfile == null && profile != null)
                {
                    Undo.RecordObject(globalVolume, "Assign Volume Profile");
                    globalVolume.sharedProfile = profile;
                    EditorUtility.SetDirty(globalVolume);
                    report.AppendLine($"  • [Global Volume] 已為既有 Global Volume 補上 {VolumeProfilePath}");
                }
                else
                {
                    report.AppendLine($"  • [Global Volume] 場景已存在 Global Volume（{globalVolume.gameObject.name}），維持現有設定");
                }
            }
        }

        private static Transform FindTransformByName(Transform root, string targetName)
        {
            if (root.name == targetName) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindTransformByName(root.GetChild(i), targetName);
                if (found != null) return found;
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
