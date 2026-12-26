using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using ParkourTraps.Player;

namespace OnlyUp
{
    public class OnlyUpHUD : MonoBehaviour
    {
        [Header("Target & Course Settings")]
        [Tooltip("玩家追蹤目標（預設自動綁定 Player_RagdollTest）。")]
        public Transform playerTarget;

        [Tooltip("玩家重生與存檔點系統（PlayerRespawnHandler）。")]
        public PlayerRespawnHandler respawnHandler;

        [Tooltip("舊版 PlayerCheckpointSystem 相容欄位（若無新版 PlayerRespawnHandler 則退回使用）。")]
        public PlayerCheckpointSystem checkpointSystem;

        [Tooltip("通關目標高度（公尺）。")]
        public float summitHeight = 550f;

        [Tooltip("場景總存檔點數量（0 代表執行時自動統計所有 CheckpointZone）。")]
        public int totalCheckpoints = 0;

        [Header("Scene UI References（可由 Tools/OnlyUp/Setup Or Fix Game UI 自動建立綁定）")]
        public Canvas hudCanvas;
        public Text altitudeText;
        public Text subStatsText;
        public RectTransform progressBarFill;
        public Text checkpointText;
        public Text controlsHintText;
        public GameObject toastPanel;
        public Text toastText;

        private readonly List<CheckpointZone> _registeredCheckpoints = new List<CheckpointZone>();
        private readonly List<FinishZone> _registeredFinishZones = new List<FinishZone>();

        private float _peakAltitude;
        private float _elapsedTime;
        private bool _hasFinished;
        private int _lastReportedCheckpointOrder = int.MinValue;
        private int _reachedCheckpoints;
        private float _toastTimer;
        private bool _wasWaitingForRespawn;

        private const string DefaultControlsHint = "WASD 移動  |  Shift 衝刺  |  Space 跳躍  |  R 鍵：回到存檔點";
        private const string KillZoneRespawnHint = "已掉落！請按 R 鍵回到最新存檔點";

        private void Start()
        {
            ResolvePlayerReferences();
            DiscoverAndSubscribeCourseZones();

            if (hudCanvas == null || altitudeText == null || checkpointText == null)
            {
                BuildOrReuseHudCanvas(this);
            }
            else
            {
                ApplyRuntimeChineseFontIfNeeded();
            }

            if (toastPanel != null)
            {
                toastPanel.SetActive(false);
            }

            if (controlsHintText != null)
            {
                controlsHintText.text = DefaultControlsHint;
            }

            RefreshHudDisplay(force: true);
        }

        private void OnDestroy()
        {
            if (checkpointSystem != null)
            {
                checkpointSystem.OnStatusMessage -= ShowToast;
            }

            if (respawnHandler != null)
            {
                respawnHandler.onEnterKillZone.RemoveListener(HandleEnteredKillZone);
                respawnHandler.onRespawn.RemoveListener(HandleRespawned);
            }

            for (int i = 0; i < _registeredCheckpoints.Count; i++)
            {
                if (_registeredCheckpoints[i] != null)
                {
                    _registeredCheckpoints[i].onActivated.RemoveListener(HandleCheckpointActivated);
                }
            }

            for (int i = 0; i < _registeredFinishZones.Count; i++)
            {
                if (_registeredFinishZones[i] != null)
                {
                    _registeredFinishZones[i].onFinish.RemoveListener(HandleFinishReached);
                }
            }
        }

        private void Update()
        {
            if (playerTarget == null)
            {
                ResolvePlayerReferences();
            }

            if (!_hasFinished)
            {
                _elapsedTime += Time.deltaTime;
            }

            // 輪詢防呆：若存檔順序透過其他途徑推進（例如動態載入的 Chunk），即時同步進度與提示
            if (respawnHandler != null)
            {
                int currentOrder = respawnHandler.HighestCheckpointOrder;
                if (currentOrder > 0 && currentOrder != _lastReportedCheckpointOrder)
                {
                    _lastReportedCheckpointOrder = currentOrder;
                    _reachedCheckpoints = Mathf.Max(_reachedCheckpoints, currentOrder);
                    ShowToast($"已抵達存檔點！（存檔點 {_reachedCheckpoints} / {Mathf.Max(totalCheckpoints, _reachedCheckpoints)}）", new Color(0.35f, 1f, 0.55f), 3.5f);
                }

                bool isWaiting = respawnHandler.IsWaitingForRespawn;
                if (isWaiting != _wasWaitingForRespawn)
                {
                    _wasWaitingForRespawn = isWaiting;
                    UpdateControlsHintStyle(isWaiting);
                }
            }

            RefreshHudDisplay(force: false);

            if (_toastTimer > 0f)
            {
                _toastTimer -= Time.deltaTime;
                if (_toastTimer <= 0f)
                {
                    if (toastText != null) toastText.text = string.Empty;
                    if (toastPanel != null) toastPanel.SetActive(false);
                }
            }
        }

        public void ShowToast(string message)
        {
            ShowToast(message, new Color(1f, 0.92f, 0.35f), 3.5f);
        }

        public void ShowToast(string message, Color textColor, float durationSeconds)
        {
            if (toastText == null) return;
            toastText.text = message;
            toastText.color = textColor;
            if (toastPanel != null)
            {
                toastPanel.SetActive(!string.IsNullOrEmpty(message));
            }
            _toastTimer = durationSeconds;
        }

        private void ResolvePlayerReferences()
        {
            if (respawnHandler == null)
            {
                if (playerTarget != null)
                {
                    respawnHandler = playerTarget.GetComponent<PlayerRespawnHandler>();
                }
                if (respawnHandler == null)
                {
                    respawnHandler = FindFirstObjectByType<PlayerRespawnHandler>();
                }
            }

            if (playerTarget == null)
            {
                if (respawnHandler != null)
                {
                    playerTarget = respawnHandler.transform;
                }
                else
                {
                    ThirdPersonParkourController parkour = FindFirstObjectByType<ThirdPersonParkourController>();
                    if (parkour != null)
                    {
                        playerTarget = parkour.transform;
                    }
                    else
                    {
                        GameObject tagged = GameObject.FindWithTag("Player");
                        if (tagged != null) playerTarget = tagged.transform;
                    }
                }
            }

            if (respawnHandler != null)
            {
                respawnHandler.onEnterKillZone.RemoveListener(HandleEnteredKillZone);
                respawnHandler.onRespawn.RemoveListener(HandleRespawned);
                respawnHandler.onEnterKillZone.AddListener(HandleEnteredKillZone);
                respawnHandler.onRespawn.AddListener(HandleRespawned);
            }

            if (checkpointSystem == null && playerTarget != null)
            {
                checkpointSystem = playerTarget.GetComponent<PlayerCheckpointSystem>();
            }
            if (checkpointSystem != null)
            {
                checkpointSystem.OnStatusMessage -= ShowToast;
                checkpointSystem.OnStatusMessage += ShowToast;
            }
        }

        private void DiscoverAndSubscribeCourseZones()
        {
            _registeredCheckpoints.Clear();
            _registeredFinishZones.Clear();

            // 包含目前被 HeightChunkStreamer 暫時停用的 Chunk 內存檔環，確保總數與事件完全正確
            CheckpointZone[] zones = FindObjectsByType<CheckpointZone>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            int maxOrder = 0;
            for (int i = 0; i < zones.Length; i++)
            {
                CheckpointZone z = zones[i];
                if (z == null || z.gameObject.scene != gameObject.scene) continue;
                _registeredCheckpoints.Add(z);
                z.onActivated.RemoveListener(HandleCheckpointActivated);
                z.onActivated.AddListener(HandleCheckpointActivated);
                if (z.CheckpointOrder > maxOrder) maxOrder = z.CheckpointOrder;
            }

            if (maxOrder > 0)
            {
                totalCheckpoints = Mathf.Max(maxOrder, _registeredCheckpoints.Count);
            }
            else if (_registeredCheckpoints.Count > 0)
            {
                totalCheckpoints = _registeredCheckpoints.Count;
            }

            FinishZone[] finishes = FindObjectsByType<FinishZone>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < finishes.Length; i++)
            {
                FinishZone f = finishes[i];
                if (f == null || f.gameObject.scene != gameObject.scene) continue;
                _registeredFinishZones.Add(f);
                f.onFinish.RemoveListener(HandleFinishReached);
                f.onFinish.AddListener(HandleFinishReached);
            }
        }

        private void HandleCheckpointActivated()
        {
            int order = respawnHandler != null && respawnHandler.HighestCheckpointOrder > 0
                ? respawnHandler.HighestCheckpointOrder
                : _reachedCheckpoints + 1;

            _lastReportedCheckpointOrder = order;
            _reachedCheckpoints = Mathf.Max(_reachedCheckpoints, order);
            int denom = Mathf.Max(totalCheckpoints, _reachedCheckpoints);
            ShowToast($"已抵達存檔點！（存檔點 {_reachedCheckpoints} / {denom}）", new Color(0.35f, 1f, 0.55f), 3.5f);
        }

        private void HandleFinishReached()
        {
            _hasFinished = true;
            TimeSpan ts = TimeSpan.FromSeconds(_elapsedTime);
            ShowToast($"恭喜通關！登頂 {summitHeight:F0}m（耗時 {ts.Minutes:00}:{ts.Seconds:00}）", new Color(0.35f, 0.92f, 1f), 8.0f);
        }

        private void HandleEnteredKillZone()
        {
            _wasWaitingForRespawn = true;
            UpdateControlsHintStyle(true);
            ShowToast("掉出界外！按 R 鍵回到最新存檔點", new Color(1f, 0.45f, 0.35f), 4.0f);
        }

        private void HandleRespawned()
        {
            _wasWaitingForRespawn = false;
            UpdateControlsHintStyle(false);
            ShowToast("已回到存檔點！", new Color(0.85f, 0.95f, 1f), 2.5f);
        }

        private void UpdateControlsHintStyle(bool waitingForRespawn)
        {
            if (controlsHintText == null) return;
            if (waitingForRespawn)
            {
                controlsHintText.text = KillZoneRespawnHint;
                controlsHintText.color = new Color(1f, 0.85f, 0.25f, 1f);
            }
            else
            {
                controlsHintText.text = DefaultControlsHint;
                controlsHintText.color = new Color(0.92f, 0.95f, 1f, 1f);
            }
        }

        private void RefreshHudDisplay(bool force)
        {
            float alt = 0f;
            if (playerTarget != null)
            {
                alt = Mathf.Max(0f, playerTarget.position.y);
            }
            else if (checkpointSystem != null)
            {
                alt = checkpointSystem.CurrentAltitude;
            }

            if (alt > _peakAltitude) _peakAltitude = alt;

            float safeSummit = Mathf.Max(1f, summitHeight);
            float pct = Mathf.Clamp01(alt / safeSummit);
            TimeSpan ts = TimeSpan.FromSeconds(_elapsedTime);

            if (altitudeText != null)
            {
                altitudeText.text = $"高度：{Mathf.RoundToInt(alt)}m / {Mathf.RoundToInt(safeSummit)}m";
            }

            if (subStatsText != null)
            {
                subStatsText.text = $"進度 {pct * 100f:F0}%   |   最高 {Mathf.RoundToInt(_peakAltitude)}m   |   時間 {ts.Minutes:00}:{ts.Seconds:00}";
            }

            if (progressBarFill != null)
            {
                progressBarFill.anchorMin = new Vector2(0f, 0f);
                progressBarFill.anchorMax = new Vector2(pct, 1f);
                progressBarFill.offsetMin = Vector2.zero;
                progressBarFill.offsetMax = Vector2.zero;
            }

            if (checkpointText != null)
            {
                int currentCp = respawnHandler != null && respawnHandler.HighestCheckpointOrder > 0
                    ? respawnHandler.HighestCheckpointOrder
                    : _reachedCheckpoints;
                int denom = Mathf.Max(totalCheckpoints, currentCp);
                checkpointText.text = denom > 0
                    ? $"存檔點：{currentCp} / {denom}"
                    : $"存檔點：{currentCp}";
            }
        }

        private void ApplyRuntimeChineseFontIfNeeded()
        {
            Font font = ResolveBestUiFont(24);
            if (font == null) return;

            if (altitudeText != null) altitudeText.font = font;
            if (subStatsText != null) subStatsText.font = font;
            if (checkpointText != null) checkpointText.font = font;
            if (controlsHintText != null) controlsHintText.font = font;
            if (toastText != null) toastText.font = font;
        }

        /// <summary>
        /// 優先載入系統繁體中文字體（微軟正黑體等）確保中文清晰顯示，不支援時自動退回 Unity 內建字體。
        /// </summary>
        public static Font ResolveBestUiFont(int baseSize = 24)
        {
            try
            {
                Font osFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft JhengHei", "Microsoft YaHei", "PingFang TC", "Noto Sans CJK TC", "Arial" },
                    baseSize);
                if (osFont != null) return osFont;
            }
            catch
            {
                // 部分平台或無頭模式不支援 OS Font 時直接退回內建字體
            }

            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        /// <summary>
        /// 建立完整、高對比、1920x1080 自適應（Scale With Screen Size, Match=0.5）的 HUD Canvas，
        /// 同時供執行期 Fallback 與編輯器工具 Tools/OnlyUp/Setup Or Fix Game UI 共用。
        /// </summary>
        public static Canvas BuildOrReuseHudCanvas(OnlyUpHUD hud, Transform canvasParent = null)
        {
            if (hud == null) return null;

            Transform parent = canvasParent != null ? canvasParent : hud.transform;
            // 編輯器模式下使用可安全序列化的 Unity 內建字體，進入執行期後 Start() 會自動套用系統繁體中文字體
            Font font = Application.isPlaying
                ? ResolveBestUiFont(24)
                : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            GameObject canvasGo = new GameObject("OnlyUp_HUD_Canvas");
            canvasGo.transform.SetParent(parent, false);

            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50;

            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();

            Color panelBg = new Color(0.05f, 0.08f, 0.14f, 0.72f);

            // 1. 左上角：高度、簡易進度條與副統計
            GameObject topLeftPanel = CreatePanel(
                canvasGo.transform, "TopLeft_AltitudePanel",
                anchorMin: new Vector2(0f, 1f), anchorMax: new Vector2(0f, 1f), pivot: new Vector2(0f, 1f),
                anchoredPos: new Vector2(28f, -24f), size: new Vector2(440f, 128f), color: panelBg);

            Text altText = CreateText(
                topLeftPanel.transform, "AltitudeText", font, 32, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft,
                anchorMin: new Vector2(0f, 1f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(0.5f, 1f),
                anchoredPos: new Vector2(0f, -12f), size: new Vector2(-36f, 44f));
            altText.text = $"高度：0m / {Mathf.RoundToInt(Mathf.Max(1f, hud.summitHeight))}m";

            // 簡易水平進度條
            GameObject barBg = CreatePanel(
                topLeftPanel.transform, "ProgressBarBg",
                anchorMin: new Vector2(0f, 1f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(0.5f, 1f),
                anchoredPos: new Vector2(0f, -64f), size: new Vector2(-36f, 16f), color: new Color(1f, 1f, 1f, 0.16f));

            GameObject barFillGo = new GameObject("ProgressBarFill");
            barFillGo.transform.SetParent(barBg.transform, false);
            RectTransform barFillRt = barFillGo.AddComponent<RectTransform>();
            barFillRt.anchorMin = new Vector2(0f, 0f);
            barFillRt.anchorMax = new Vector2(0f, 1f);
            barFillRt.offsetMin = Vector2.zero;
            barFillRt.offsetMax = Vector2.zero;
            Image barFillImg = barFillGo.AddComponent<Image>();
            barFillImg.color = new Color(0.24f, 0.84f, 1f, 0.95f);

            Text subText = CreateText(
                topLeftPanel.transform, "SubStatsText", font, 17, FontStyle.Normal, new Color(0.84f, 0.90f, 0.96f), TextAnchor.MiddleLeft,
                anchorMin: new Vector2(0f, 0f), anchorMax: new Vector2(1f, 0f), pivot: new Vector2(0.5f, 0f),
                anchoredPos: new Vector2(0f, 12f), size: new Vector2(-36f, 28f));
            subText.text = "進度 0%   |   最高 0m   |   時間 00:00";

            // 2. 右上角：存檔點進度
            GameObject topRightPanel = CreatePanel(
                canvasGo.transform, "TopRight_CheckpointPanel",
                anchorMin: new Vector2(1f, 1f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(1f, 1f),
                anchoredPos: new Vector2(-28f, -24f), size: new Vector2(270f, 64f), color: panelBg);

            Text cpText = CreateText(
                topRightPanel.transform, "CheckpointText", font, 26, FontStyle.Bold, new Color(1f, 0.92f, 0.35f), TextAnchor.MiddleCenter,
                anchorMin: new Vector2(0f, 0f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(0.5f, 0.5f),
                anchoredPos: Vector2.zero, size: new Vector2(-24f, -12f));
            cpText.text = hud.totalCheckpoints > 0 ? $"存檔點：0 / {hud.totalCheckpoints}" : "存檔點：0 / 7";

            // 3. 畫面上方中央：短暫提示字（抵達存檔點／恭喜通關）
            GameObject toastBg = CreatePanel(
                canvasGo.transform, "TopCenter_ToastPanel",
                anchorMin: new Vector2(0.5f, 1f), anchorMax: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                anchoredPos: new Vector2(0f, -28f), size: new Vector2(640f, 58f), color: new Color(0.04f, 0.06f, 0.11f, 0.80f));

            Text toastTxt = CreateText(
                toastBg.transform, "ToastText", font, 26, FontStyle.Bold, new Color(0.35f, 1f, 0.55f), TextAnchor.MiddleCenter,
                anchorMin: new Vector2(0f, 0f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(0.5f, 0.5f),
                anchoredPos: Vector2.zero, size: new Vector2(-28f, -8f));
            toastTxt.text = string.Empty;
            toastBg.SetActive(false);

            // 4. 左下角：常駐操作提示（含 R 鍵回到存檔點）
            GameObject bottomLeftPanel = CreatePanel(
                canvasGo.transform, "BottomLeft_ControlsPanel",
                anchorMin: new Vector2(0f, 0f), anchorMax: new Vector2(0f, 0f), pivot: new Vector2(0f, 0f),
                anchoredPos: new Vector2(28f, 24f), size: new Vector2(640f, 48f), color: new Color(0.05f, 0.08f, 0.14f, 0.68f));

            Text hintTxt = CreateText(
                bottomLeftPanel.transform, "ControlsHintText", font, 18, FontStyle.Bold, new Color(0.92f, 0.95f, 1f), TextAnchor.MiddleLeft,
                anchorMin: new Vector2(0f, 0f), anchorMax: new Vector2(1f, 1f), pivot: new Vector2(0.5f, 0.5f),
                anchoredPos: Vector2.zero, size: new Vector2(-32f, -8f));
            hintTxt.text = DefaultControlsHint;

            hud.hudCanvas = canvas;
            hud.altitudeText = altText;
            hud.subStatsText = subText;
            hud.progressBarFill = barFillRt;
            hud.checkpointText = cpText;
            hud.controlsHintText = hintTxt;
            hud.toastPanel = toastBg;
            hud.toastText = toastTxt;

            return canvas;
        }

        private static GameObject CreatePanel(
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

        private static Text CreateText(
            Transform parent,
            string name,
            Font font,
            int fontSize,
            FontStyle style,
            Color color,
            TextAnchor align,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size)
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
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = align;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;

            Shadow shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(1.5f, -1.5f);

            return txt;
        }
    }
}
