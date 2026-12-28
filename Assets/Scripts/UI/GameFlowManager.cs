using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif
using ParkourTraps.Player;

namespace OnlyUp
{
    public enum GameFlowState
    {
        StartScreen,
        Playing,
        Finished
    }

    /// <summary>
    /// 遊戲流程與開始／結束（通關結算）UI 總控（掛載於 OnlyUp_Manager）：
    /// - StartScreen：鎖定玩家與相機、暫停計時並隱藏 OnlyUpHUD、解鎖游標、屏蔽 0~6 / R / G / F 測試快捷鍵。
    /// - Playing：隱藏開始／結束 UI、顯示 OnlyUpHUD、從 00:00 開始計時並解鎖角色與滑鼠視角。
    /// - Finished：停止計時、隱藏 OnlyUpHUD、鎖定角色與相機、解鎖游標、顯示通關結算數據與 PlayerPrefs 歷史最佳紀錄。
    /// - Unity Editor 內提供右鍵選單「Test Trigger Finish」與 F10 快捷鍵，無需爬完 550m 即可預覽測試結束 UI。
    /// </summary>
    [DisallowMultipleComponent]
    public class GameFlowManager : MonoBehaviour
    {
        private const string BestTimePrefsKey = "OnlyUp550m_BestClearTimeSeconds";

        public static GameFlowManager Instance { get; private set; }

        /// <summary>
        /// 當場景存在 GameFlowManager 時，僅於 Playing 狀態允許 0~6 / R / G / F 等遊戲內按鍵。
        /// </summary>
        public static bool AllowGameplayHotkeys => Instance == null || Instance.CurrentState == GameFlowState.Playing;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Instance = null;
        }

        [Header("遊戲流程設定")]
        [Tooltip("進入場景時預設顯示開始標題畫面（StartScreen）。")]
        [SerializeField] private bool startInTitleScreen = true;

        [Tooltip("標題畫面相機仰角（負值往上仰望 550m 高塔）。")]
        [SerializeField] private float titleCameraPitch = -14f;

        [Tooltip("標題畫面相機相對於角色正前方的偏轉角（度）。")]
        [SerializeField] private float titleCameraYawOffset = 22f;

        [Tooltip("標題畫面相機距離（公尺）。")]
        [SerializeField] private float titleCameraDistance = 7.4f;

        [Header("通關結算 UI 淡入設定")]
        [Tooltip("進入 Finished 狀態後，先讓角色獨舞幾秒再顯示右側通關結算卡片（使用 Time.unscaledDeltaTime）。")]
        [Min(0f)]
        [SerializeField] private float finishUiDelay = 2.5f;

        [Tooltip("右側通關結算卡片透過 CanvasGroup 從透明淡入到完全顯示的秒數（使用 Time.unscaledDeltaTime）。")]
        [Min(0f)]
        [SerializeField] private float finishUiFadeDuration = 0.5f;

#if UNITY_EDITOR
        [Tooltip("僅於 Unity Editor 生效：遊玩中按 F10 可直接測試觸發通關結算 UI。")]
        [SerializeField] private bool enableEditorF10FinishTest = true;
#endif

        [Header("參考物件（留空將自動搜尋）")]
        public Transform playerTarget;
        public Transform startingPlaza;
        public OnlyUpHUD hud;
        public ThirdPersonOrbitCamera orbitCamera;
        public CheckpointDebugTeleporter debugTeleporter;
        public HeightChunkStreamer chunkStreamer;

        [Header("開始與結束 UI 綁定（由 Tools/UI/Setup Start And End UI 自動建立）")]
        public Canvas startEndCanvas;
        public GameObject startScreenPanel;
        public Button startPlayButton;
        public Button startQuitButton;

        public GameObject endScreenPanel;
        public CanvasGroup endCardCanvasGroup;
        public Text endTimeValueText;
        public Text endBestRecordText;
        public GameObject endNewRecordBadge;
        public Text endHeightValueText;
        public Text endCheckpointValueText;
        public Text endFallsValueText;
        public Button endReplayButton;
        public Button endTitleButton;
        public Button endQuitButton;

        private ThirdPersonParkourController _parkourController;
        private PlayerRespawnHandler _respawnHandler;
        private PlayerRagdollController _ragdollController;
        private PlayerKnockbackReceiver _knockbackReceiver;
        private CharacterController _characterController;

        private readonly List<FinishZone> _finishZones = new List<FinishZone>();
        private readonly List<FinishGoalTrigger> _finishGoalTriggers = new List<FinishGoalTrigger>();

        private Vector3 _initialStartPos;
        private Quaternion _initialStartRot = Quaternion.identity;
        private bool _hasRecordedInitialPose;

        private int _fallOrRagdollCount;
        private float _lastFallCountTimestamp = -10f;
        private bool _isFinishUiRevealPending;
        private float _finishUiRevealElapsed;

        public GameFlowState CurrentState { get; private set; } = GameFlowState.StartScreen;
        public int FallOrRagdollCount => _fallOrRagdollCount;

        private void Awake()
        {
            Instance = this;
            CurrentState = startInTitleScreen ? GameFlowState.StartScreen : GameFlowState.Playing;
        }

        private void OnDestroy()
        {
            _isFinishUiRevealPending = false;
            if (Instance == this)
            {
                Instance = null;
            }

            if (_ragdollController != null)
            {
                _ragdollController.onEnterRagdoll.RemoveListener(HandlePlayerFallOrRagdoll);
            }
            if (_respawnHandler != null)
            {
                _respawnHandler.onEnterKillZone.RemoveListener(HandlePlayerFallOrRagdoll);
            }
            for (int i = 0; i < _finishZones.Count; i++)
            {
                if (_finishZones[i] != null)
                {
                    _finishZones[i].onFinish.RemoveListener(TriggerFinish);
                }
            }
        }

        private void Start()
        {
            ResolveReferences();
            RecordInitialStartPose();
            SubscribeGameplayEvents();
            EnsureEventSystemCompatible();
            BindUiButtons();
            ApplyChineseFontToFlowCanvas();
            EnsureEndScreenBackdropTransparent();

            if (startInTitleScreen)
            {
                EnterStartScreen(resetPlayerToStart: false);
            }
            else
            {
                EnterPlayingState(resetRun: true);
            }
        }

        private void Update()
        {
            if (_isFinishUiRevealPending)
            {
                UpdateFinishUiReveal(Time.unscaledDeltaTime);
            }

#if UNITY_EDITOR
            if (enableEditorF10FinishTest && CurrentState == GameFlowState.Playing && WasF10PressedThisFrame())
            {
                Debug.Log("[GameFlowManager] (Editor 測試快捷鍵 F10) 觸發通關結算 UI。", this);
                TriggerFinish();
            }
#endif
        }

        public void StartGame()
        {
            ResolveReferences();
            EnterPlayingState(resetRun: true);
        }

        public void ReplayGame()
        {
            ResolveReferences();
            ResetCourseProgressAndPlayerToStart();
            EnterPlayingState(resetRun: true);
        }

        public void ReturnToTitle()
        {
            ResolveReferences();
            ResetCourseProgressAndPlayerToStart();
            EnterStartScreen(resetPlayerToStart: false);
        }

        public void QuitGame()
        {
            Debug.Log("[GameFlowManager] 玩家點擊「離開遊戲」。", this);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        [ContextMenu("Test Trigger Finish")]
        public void TriggerFinish()
        {
            if (CurrentState == GameFlowState.Finished)
            {
                return;
            }

            ResolveReferences();
            CurrentState = GameFlowState.Finished;

            if (debugTeleporter != null)
            {
                debugTeleporter.ForceExitFlyModeForMenu();
            }

            if (hud != null)
            {
                hud.MarkFinishedFromFlow();
                hud.SetHudVisible(false);
            }

            if (_parkourController != null)
            {
                _parkourController.ExternalControlsLocked = true;
            }

            if (orbitCamera != null)
            {
                orbitCamera.InputLocked = true;
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            PopulateEndSummaryUI();
            EnsureEndScreenBackdropTransparent();

            if (startScreenPanel != null) startScreenPanel.SetActive(false);
            BeginFinishUiDelayedReveal();

            Debug.Log($"[GameFlowManager] 已進入 Finished 通關結算狀態（耗時：{FormatTime(GetClearTimeSeconds())}，跌落／倒地：{_fallOrRagdollCount} 次，將於 {Mathf.Max(0f, finishUiDelay):0.##}s 後淡入結算卡片）。", this);
        }

        private void EnterStartScreen(bool resetPlayerToStart)
        {
            CancelFinishUiReveal();
            CurrentState = GameFlowState.StartScreen;

            if (debugTeleporter != null)
            {
                debugTeleporter.ForceExitFlyModeForMenu();
            }

            if (resetPlayerToStart)
            {
                ResetCourseProgressAndPlayerToStart();
            }

            if (hud != null)
            {
                hud.TimerPaused = true;
                hud.SetHudVisible(false);
            }

            if (_parkourController != null)
            {
                _parkourController.ExternalControlsLocked = true;
            }

            if (orbitCamera != null)
            {
                orbitCamera.InputLocked = true;
                float baseYaw = playerTarget != null ? playerTarget.eulerAngles.y : 0f;
                orbitCamera.ApplyMenuFraming(baseYaw + titleCameraYawOffset, titleCameraPitch, titleCameraDistance, snapImmediately: true);
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (startEndCanvas != null && !startEndCanvas.gameObject.activeSelf)
            {
                startEndCanvas.gameObject.SetActive(true);
            }
            if (startScreenPanel != null) startScreenPanel.SetActive(true);
            if (endScreenPanel != null) endScreenPanel.SetActive(false);
        }

        private void EnterPlayingState(bool resetRun)
        {
            CancelFinishUiReveal();
            CurrentState = GameFlowState.Playing;

            if (resetRun)
            {
                _fallOrRagdollCount = 0;
                _lastFallCountTimestamp = -10f;
                if (hud != null)
                {
                    hud.ResetRunStats();
                }
            }

            if (startScreenPanel != null) startScreenPanel.SetActive(false);
            if (endScreenPanel != null) endScreenPanel.SetActive(false);

            if (hud != null)
            {
                hud.TimerPaused = false;
                hud.SetHudVisible(true);
            }

            if (_parkourController != null)
            {
                _parkourController.ExitVictory();
                _parkourController.ExternalControlsLocked = false;
            }

            if (orbitCamera != null)
            {
                float yaw = playerTarget != null ? playerTarget.eulerAngles.y : 0f;
                orbitCamera.RestoreGameplayFraming(yaw);
                orbitCamera.InputLocked = false;
                orbitCamera.SetGameplayCursorLock(true);
            }
            else
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void ResetCourseProgressAndPlayerToStart()
        {
            _fallOrRagdollCount = 0;
            _lastFallCountTimestamp = -10f;

            if (debugTeleporter != null)
            {
                debugTeleporter.ForceExitFlyModeForMenu();
            }

            // 重置終點與存檔點進度
            for (int i = 0; i < _finishZones.Count; i++)
            {
                if (_finishZones[i] != null) _finishZones[i].ResetFinish();
            }
            for (int i = 0; i < _finishGoalTriggers.Count; i++)
            {
                if (_finishGoalTriggers[i] != null) _finishGoalTriggers[i].ResetGoal();
            }

            if (_respawnHandler != null)
            {
                _respawnHandler.ResetCheckpointProgressOnly();
            }

            if (hud != null)
            {
                hud.ResetRunStats();
            }

            // 將角色乾淨重置回起點（StartingPlaza_0m）
            if (playerTarget == null) return;

            Vector3 spawnPos = _hasRecordedInitialPose ? _initialStartPos : ResolveStartSpawnPosition();
            Quaternion spawnRot = _hasRecordedInitialPose ? _initialStartRot : Quaternion.identity;

            if (chunkStreamer != null)
            {
                chunkStreamer.RefreshChunksForAltitude(spawnPos.y);
                Physics.SyncTransforms();
            }

            if (_ragdollController != null)
            {
                if (_ragdollController.IsRagdollActive)
                {
                    _ragdollController.ExitRagdollForRespawn();
                }
                else
                {
                    _ragdollController.CancelGetUpAnimation();
                }
            }

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ResetKnockback();
            }

            ZeroAllRigidbodies(playerTarget);

            bool hadCc = _characterController != null;
            if (_characterController != null && _characterController.enabled)
            {
                _characterController.enabled = false;
            }

            if (_parkourController != null)
            {
                _parkourController.ExitVictory();
                _parkourController.TeleportTo(spawnPos, spawnRot);
            }
            else
            {
                playerTarget.SetPositionAndRotation(spawnPos, spawnRot);
                Physics.SyncTransforms();
            }

            ZeroAllRigidbodies(playerTarget);
            if (hadCc && !_characterController.enabled)
            {
                _characterController.enabled = true;
            }
        }

        private void PopulateEndSummaryUI()
        {
            float clearTime = GetClearTimeSeconds();
            float prevBest = PlayerPrefs.GetFloat(BestTimePrefsKey, -1f);
            bool isNewRecord = clearTime > 0.05f && (prevBest <= 0f || clearTime < prevBest);
            float displayBest = isNewRecord ? clearTime : (prevBest > 0f ? prevBest : clearTime);

            if (isNewRecord)
            {
                PlayerPrefs.SetFloat(BestTimePrefsKey, clearTime);
                PlayerPrefs.Save();
            }

            if (endTimeValueText != null)
            {
                endTimeValueText.text = FormatTime(clearTime);
            }

            if (endBestRecordText != null)
            {
                endBestRecordText.text = isNewRecord
                    ? $"歷史最佳：{FormatTime(displayBest)}（新紀錄！）"
                    : $"歷史最佳：{FormatTime(displayBest)}";
                endBestRecordText.color = isNewRecord
                    ? new Color(1f, 0.88f, 0.25f, 1f)
                    : new Color(0.75f, 0.84f, 0.94f, 1f);
            }

            if (endNewRecordBadge != null)
            {
                endNewRecordBadge.SetActive(isNewRecord);
            }

            float targetSummit = hud != null ? Mathf.Max(1f, hud.summitHeight) : 550f;
            float measuredAlt = hud != null
                ? Mathf.Max(hud.CurrentAltitude, hud.PeakAltitude)
                : (playerTarget != null ? Mathf.Max(0f, playerTarget.position.y) : targetSummit);
            // 若已實際登頂（接近目標高度）直接顯示整潔的最終目標高度，否則顯示實際高度方便測試核對
            int displayHeight = measuredAlt >= targetSummit - 8f
                ? Mathf.RoundToInt(Mathf.Max(measuredAlt, targetSummit))
                : Mathf.RoundToInt(measuredAlt);

            if (endHeightValueText != null)
            {
                endHeightValueText.text = $"{displayHeight}m";
            }

            int reachedCp = hud != null
                ? hud.ReachedCheckpoints
                : (_respawnHandler != null ? Mathf.Max(0, _respawnHandler.HighestCheckpointOrder) : 0);
            int totalCp = hud != null ? Mathf.Max(1, hud.TotalCheckpoints) : 6;

            if (endCheckpointValueText != null)
            {
                endCheckpointValueText.text = $"{reachedCp} / {totalCp}";
            }

            if (endFallsValueText != null)
            {
                endFallsValueText.text = $"{_fallOrRagdollCount} 次";
            }
        }

        private float GetClearTimeSeconds()
        {
            return hud != null ? Mathf.Max(0f, hud.ElapsedTime) : 0f;
        }

        private void HandlePlayerFallOrRagdoll()
        {
            if (CurrentState != GameFlowState.Playing) return;
            // 避免同一次墜落同時觸發 Ragdoll + KillZone 重複加兩次
            if (Time.unscaledTime - _lastFallCountTimestamp < 0.8f) return;

            _lastFallCountTimestamp = Time.unscaledTime;
            _fallOrRagdollCount++;
        }

        private void ResolveReferences()
        {
            if (hud == null) hud = GetComponent<OnlyUpHUD>() ?? FindFirstObjectByType<OnlyUpHUD>();
            if (debugTeleporter == null) debugTeleporter = GetComponent<CheckpointDebugTeleporter>() ?? FindFirstObjectByType<CheckpointDebugTeleporter>();
            if (chunkStreamer == null) chunkStreamer = GetComponent<HeightChunkStreamer>() ?? FindFirstObjectByType<HeightChunkStreamer>();
            if (orbitCamera == null) orbitCamera = FindFirstObjectByType<ThirdPersonOrbitCamera>();

            if (startingPlaza == null)
            {
                GameObject plazaGo = GameObject.Find("StartingPlaza_0m");
                if (plazaGo != null) startingPlaza = plazaGo.transform;
            }

            if (playerTarget == null)
            {
                if (hud != null && hud.playerTarget != null)
                {
                    playerTarget = hud.playerTarget;
                }
                else
                {
                    PlayerRespawnHandler rh = FindFirstObjectByType<PlayerRespawnHandler>();
                    if (rh != null) playerTarget = rh.transform;
                    else
                    {
                        GameObject p = GameObject.Find("Player_RagdollTest") ?? GameObject.FindWithTag("Player");
                        if (p != null) playerTarget = p.transform;
                    }
                }
            }

            if (playerTarget != null)
            {
                if (_parkourController == null) _parkourController = playerTarget.GetComponent<ThirdPersonParkourController>();
                if (_respawnHandler == null) _respawnHandler = playerTarget.GetComponent<PlayerRespawnHandler>();
                if (_ragdollController == null) _ragdollController = playerTarget.GetComponent<PlayerRagdollController>();
                if (_knockbackReceiver == null) _knockbackReceiver = playerTarget.GetComponent<PlayerKnockbackReceiver>();
                if (_characterController == null) _characterController = playerTarget.GetComponent<CharacterController>();
            }
        }

        private void RecordInitialStartPose()
        {
            if (_hasRecordedInitialPose) return;

            if (_respawnHandler != null)
            {
                _initialStartPos = _respawnHandler.InitialSpawnPosition;
                _initialStartRot = _respawnHandler.InitialSpawnRotation;
                _hasRecordedInitialPose = true;
            }
            else if (playerTarget != null)
            {
                _initialStartPos = playerTarget.position;
                _initialStartRot = playerTarget.rotation;
                _hasRecordedInitialPose = true;
            }
            else
            {
                _initialStartPos = ResolveStartSpawnPosition();
                _initialStartRot = Quaternion.identity;
                _hasRecordedInitialPose = true;
            }
        }

        private Vector3 ResolveStartSpawnPosition()
        {
            if (startingPlaza != null)
            {
                float surfaceY = startingPlaza.position.y;
                Collider col = startingPlaza.GetComponentInChildren<Collider>();
                if (col != null) surfaceY = col.bounds.max.y;
                return new Vector3(startingPlaza.position.x, surfaceY + 0.5f, startingPlaza.position.z);
            }
            return new Vector3(0f, 1.0f, 0f);
        }

        private void SubscribeGameplayEvents()
        {
            if (_ragdollController != null)
            {
                _ragdollController.onEnterRagdoll.RemoveListener(HandlePlayerFallOrRagdoll);
                _ragdollController.onEnterRagdoll.AddListener(HandlePlayerFallOrRagdoll);
            }

            if (_respawnHandler != null)
            {
                _respawnHandler.onEnterKillZone.RemoveListener(HandlePlayerFallOrRagdoll);
                _respawnHandler.onEnterKillZone.AddListener(HandlePlayerFallOrRagdoll);
            }

            _finishZones.Clear();
            FinishZone[] zones = FindObjectsByType<FinishZone>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < zones.Length; i++)
            {
                FinishZone z = zones[i];
                if (z == null || z.gameObject.scene != gameObject.scene) continue;
                _finishZones.Add(z);
                z.onFinish.RemoveListener(TriggerFinish);
                z.onFinish.AddListener(TriggerFinish);
            }

            _finishGoalTriggers.Clear();
            FinishGoalTrigger[] goals = FindObjectsByType<FinishGoalTrigger>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < goals.Length; i++)
            {
                FinishGoalTrigger g = goals[i];
                if (g == null || g.gameObject.scene != gameObject.scene) continue;
                _finishGoalTriggers.Add(g);
            }
        }

        private void BindUiButtons()
        {
            BindButton(startPlayButton, StartGame);
            BindButton(startQuitButton, QuitGame);
            BindButton(endReplayButton, ReplayGame);
            BindButton(endTitleButton, ReturnToTitle);
            BindButton(endQuitButton, QuitGame);
        }

        private static void BindButton(Button btn, UnityEngine.Events.UnityAction action)
        {
            if (btn == null) return;
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(action);
        }

        private void BeginFinishUiDelayedReveal()
        {
            CanvasGroup cg = ResolveEndCardCanvasGroup();
            float delay = Mathf.Max(0f, finishUiDelay);
            float fadeDuration = Mathf.Max(0f, finishUiFadeDuration);

            _finishUiRevealElapsed = 0f;

            if (delay <= 0f && fadeDuration <= 0f)
            {
                _isFinishUiRevealPending = false;
                if (startEndCanvas != null && !startEndCanvas.gameObject.activeSelf)
                {
                    startEndCanvas.gameObject.SetActive(true);
                }
                if (endScreenPanel != null)
                {
                    endScreenPanel.SetActive(true);
                }
                if (cg != null)
                {
                    cg.alpha = 1f;
                    cg.interactable = true;
                    cg.blocksRaycasts = true;
                }
                return;
            }

            if (cg != null)
            {
                cg.alpha = 0f;
                cg.interactable = false;
                cg.blocksRaycasts = false;
            }

            if (endScreenPanel != null)
            {
                endScreenPanel.SetActive(delay <= 0f);
            }

            if (delay <= 0f && startEndCanvas != null && !startEndCanvas.gameObject.activeSelf)
            {
                startEndCanvas.gameObject.SetActive(true);
            }

            _isFinishUiRevealPending = true;
        }

        private void UpdateFinishUiReveal(float unscaledDeltaTime)
        {
            if (CurrentState != GameFlowState.Finished)
            {
                CancelFinishUiReveal();
                return;
            }

            _finishUiRevealElapsed += Mathf.Max(0f, unscaledDeltaTime);

            float delay = Mathf.Max(0f, finishUiDelay);
            if (_finishUiRevealElapsed < delay)
            {
                return;
            }

            if (startEndCanvas != null && !startEndCanvas.gameObject.activeSelf)
            {
                startEndCanvas.gameObject.SetActive(true);
            }
            if (endScreenPanel != null && !endScreenPanel.activeSelf)
            {
                endScreenPanel.SetActive(true);
            }

            CanvasGroup cg = ResolveEndCardCanvasGroup();
            float fadeDuration = Mathf.Max(0f, finishUiFadeDuration);
            float fadeElapsed = _finishUiRevealElapsed - delay;

            if (fadeDuration <= 0.0001f || fadeElapsed >= fadeDuration)
            {
                if (cg != null)
                {
                    cg.alpha = 1f;
                    cg.interactable = true;
                    cg.blocksRaycasts = true;
                }
                _isFinishUiRevealPending = false;
            }
            else if (cg != null)
            {
                float t = Mathf.Clamp01(fadeElapsed / fadeDuration);
                cg.alpha = t * t * (3f - 2f * t);
                cg.interactable = false;
                cg.blocksRaycasts = false;
            }
        }

        private void CancelFinishUiReveal()
        {
            _isFinishUiRevealPending = false;
            _finishUiRevealElapsed = 0f;

            CanvasGroup cg = ResolveEndCardCanvasGroup();
            if (cg != null)
            {
                cg.alpha = 0f;
                cg.interactable = false;
                cg.blocksRaycasts = false;
            }
        }

        private CanvasGroup ResolveEndCardCanvasGroup()
        {
            if (endCardCanvasGroup != null)
            {
                return endCardCanvasGroup;
            }

            if (endScreenPanel == null)
            {
                return null;
            }

            Transform cardTransform = endScreenPanel.transform.Find("EndCard");
            if (cardTransform != null)
            {
                endCardCanvasGroup = cardTransform.GetComponent<CanvasGroup>();
                if (endCardCanvasGroup == null)
                {
                    endCardCanvasGroup = cardTransform.gameObject.AddComponent<CanvasGroup>();
                }
                return endCardCanvasGroup;
            }

            endCardCanvasGroup = endScreenPanel.GetComponentInChildren<CanvasGroup>(true)
                ?? endScreenPanel.GetComponent<CanvasGroup>()
                ?? endScreenPanel.AddComponent<CanvasGroup>();
            return endCardCanvasGroup;
        }

        private void EnsureEndScreenBackdropTransparent()
        {
            if (endScreenPanel == null) return;
            Image backdrop = endScreenPanel.GetComponent<Image>();
            if (backdrop != null)
            {
                backdrop.color = new Color(0f, 0f, 0f, 0f);
                backdrop.raycastTarget = false;
                backdrop.enabled = false;
            }
        }

        private void ApplyChineseFontToFlowCanvas()
        {
            if (startEndCanvas == null) return;
            Font font = OnlyUpHUD.ResolveBestUiFont(24);
            if (font == null || font.material == null) return;

            Text[] texts = startEndCanvas.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null)
                {
                    texts[i].font = font;
                }
            }
        }

        private void EnsureEventSystemCompatible()
        {
            EventSystem es = EventSystem.current ?? FindFirstObjectByType<EventSystem>();
            if (es == null)
            {
                GameObject esGo = new GameObject("EventSystem");
                es = esGo.AddComponent<EventSystem>();
            }

#if ENABLE_INPUT_SYSTEM
            StandaloneInputModule legacy = es.GetComponent<StandaloneInputModule>();
            if (legacy != null)
            {
                legacy.enabled = false;
            }
            if (es.GetComponent<InputSystemUIInputModule>() == null)
            {
                es.gameObject.AddComponent<InputSystemUIInputModule>();
            }
#endif
        }

        private static void ZeroAllRigidbodies(Transform root)
        {
            if (root == null) return;
            Rigidbody[] rbs = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                Rigidbody rb = rbs[i];
                if (rb == null || rb.isKinematic) continue;
#if UNITY_6000_0_OR_NEWER
                rb.linearVelocity = Vector3.zero;
#else
                rb.velocity = Vector3.zero;
#endif
                rb.angularVelocity = Vector3.zero;
            }
        }

        private static string FormatTime(float seconds)
        {
            TimeSpan ts = TimeSpan.FromSeconds(Mathf.Max(0f, seconds));
            int totalMins = (int)ts.TotalMinutes;
            return $"{totalMins:00}:{ts.Seconds:00}";
        }

#if UNITY_EDITOR
        private static bool WasF10PressedThisFrame()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                return Keyboard.current.f10Key.wasPressedThisFrame;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            return Input.GetKeyDown(KeyCode.F10);
#else
            return false;
#endif
        }
#endif
    }
}
