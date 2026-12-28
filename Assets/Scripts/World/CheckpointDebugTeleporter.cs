using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using ParkourTraps.Player;

namespace OnlyUp
{
    /// <summary>
    /// 關卡測試用快捷鍵瞬移工具（掛載於 OnlyUp_Manager）：
    /// - 按鍵盤上方數字鍵 1~6（或小鍵盤 Keypad1~6）：瞬移至對應第 1~6 個存檔點上方（Y + 1.0m）
    /// - 按鍵盤數字鍵 0（或小鍵盤 Keypad0）：瞬移回起點（StartingPlaza_0m）
    /// 瞬移時自動清除慣性、恢復布娃娃站立、喚醒目標高度 Chunk，並同步 currentCheckpoint 與右上角存檔點 UI。
    /// </summary>
    public class CheckpointDebugTeleporter : MonoBehaviour
    {
        [Header("防呆開關（避免正式版忘記關閉）")]
        [Tooltip("是否啟用數字鍵 0~6 瞬移測試功能。")]
        public bool enableDebugTeleport = true;

        [Tooltip("勾選時僅在 Unity Editor 或 Development Build 中生效，正式 Release 打包自動停用。")]
        public bool onlyInEditorOrDevelopmentBuild = true;

        [Header("無敵與飛行測試模式（預設關閉）")]
        [Tooltip("是否在測試環境啟用 G 鍵（無敵模式）與 F 鍵（飛行模式）。")]
        public bool enableGodAndFlyHotkeys = true;

        [Tooltip("飛行模式一般速度（m/s）。")]
        [Min(1f)]
        [SerializeField] private float flyMoveSpeed = 14f;

        [Tooltip("飛行模式按住 LeftShift 的加速速度（m/s）。")]
        [Min(2f)]
        [SerializeField] private float flyBoostSpeed = 32f;

        [Header("瞬移高度補償")]
        [Tooltip("瞬移至存檔點／起點表面上方時額外加高的高度（公尺），避免角色卡進地板。")]
        [Min(0f)]
        [SerializeField] private float teleportHeightOffset = 1.0f;

        [Header("參考物件（留空將於執行時自動尋找）")]
        [SerializeField] private Transform playerTarget;
        [SerializeField] private Transform startingPlaza;
        [SerializeField] private OnlyUpHUD hud;
        [SerializeField] private HeightChunkStreamer chunkStreamer;

        private readonly Dictionary<int, CheckpointZone> _checkpointsByOrder = new Dictionary<int, CheckpointZone>();
        private readonly List<CheckpointZone> _sortedCheckpoints = new List<CheckpointZone>();

        private PlayerRespawnHandler _respawnHandler;
        private PlayerRagdollController _ragdollController;
        private ThirdPersonParkourController _parkourController;
        private PlayerKnockbackReceiver _knockbackReceiver;
        private CharacterController _characterController;

        // 測試無敵模式（G 鍵）與飛行模式（F 鍵），預設皆為關閉
        private bool _godModeEnabled;
        private bool _flyModeEnabled;
        private bool _hasLastSafeGroundPose;
        private Vector3 _lastSafeGroundPos;
        private Quaternion _lastSafeGroundRot = Quaternion.identity;
        private GUIStyle _godBannerStyle;
        private GUIStyle _flyBannerStyle;
        private GUIStyle _inspectorTextStyle;

        // 無敵／飛行模式即時「踩踏與貼身物件」抓鬼探測快取
        private float _nextDebugProbeTime;
        private float _nextNoColMeshCacheTime;
        private readonly List<MeshFilter> _cachedNoColliderMeshes = new List<MeshFilter>();
        private string _debugGroundInfo = "Ground: (偵測中...)";
        private string _debugOverlapInfo = "Overlap: (None)";
        private bool _debugGroundIsInvisible;
        private bool _debugHasOverlapIssue;

        public bool IsGodModeEnabled => _godModeEnabled;
        public bool IsFlyModeEnabled => _flyModeEnabled;

        private void OnDisable()
        {
            if (_godModeEnabled)
            {
                _godModeEnabled = false;
                PlayerRagdollController.IsGlobalGodModeActive = false;
            }
            if (_flyModeEnabled)
            {
                SetFlyMode(false);
            }
        }

        private void Start()
        {
            _godModeEnabled = false;
            _flyModeEnabled = false;
            PlayerRagdollController.IsGlobalGodModeActive = false;
            ResolveReferences();
            DiscoverCheckpoints();
        }

        private void Update()
        {
            if (!IsDebugTeleportAllowed())
            {
                return;
            }

            // 在 StartScreen 與 Finished 狀態下暫時屏蔽 0~6、R、G、F 等遊戲中測試快捷鍵
            if (!GameFlowManager.AllowGameplayHotkeys)
            {
                if (_flyModeEnabled)
                {
                    SetFlyMode(false);
                }
                return;
            }

            ResolveReferences();

            // 1. 記錄玩家最後安全落地位置（供無敵模式免疫 World_KillZone 掉落時即時傳回）
            TrackLastSafeGroundedPose();

            // 2. G 鍵切換無敵模式、F 鍵切換飛行模式（不衝突 0~6 與 R 鍵）
            if (enableGodAndFlyHotkeys)
            {
                if (WasKeyPressedThisFrame(KeyCode.G))
                {
                    ToggleGodMode();
                }

                if (WasKeyPressedThisFrame(KeyCode.F))
                {
                    ToggleFlyMode();
                }
            }

            // 3. 飛行模式移動更新（WASD + Space 上升 + LeftCtrl 下降 + LeftShift 加速）
            if (_flyModeEnabled)
            {
                if (WasKeyPressedThisFrame(KeyCode.R))
                {
                    SetFlyMode(false);
                }
                else
                {
                    UpdateFlyModeMovement();
                }
            }

            // 3.5 無敵或飛行模式開啟時，即時更新腳下 Ground 與身體 Overlap 抓鬼資訊
            if ((_godModeEnabled || _flyModeEnabled) && playerTarget != null)
            {
                UpdateCollisionDebugProbe();
            }

            // 4. 數字鍵 0~6 存檔點瞬移
            int requestedSlot = ReadPressedTeleportSlot();
            if (requestedSlot < 0)
            {
                return;
            }

            if (requestedSlot == 0)
            {
                TeleportToStart();
            }
            else
            {
                TeleportToCheckpoint(requestedSlot);
            }
        }

        public void ToggleGodMode()
        {
            _godModeEnabled = !_godModeEnabled;
            PlayerRagdollController.IsGlobalGodModeActive = _godModeEnabled;

            if (_godModeEnabled)
            {
                // 開啟無敵時若正被擊飛或倒地，立刻清除擊飛並起身
                if (_knockbackReceiver != null) _knockbackReceiver.ClearKnockback();
                if (_ragdollController != null && _ragdollController.IsRagdollActive)
                {
                    _ragdollController.ExitRagdollForRespawn();
                }
            }

            Debug.Log($"[GodMode] 無敵模式已{(_godModeEnabled ? "開啟 (ON) - 免疫所有陷阱擊飛／布娃娃／掉落死亡" : "關閉 (OFF)")}", this);
        }

        public void ToggleFlyMode()
        {
            SetFlyMode(!_flyModeEnabled);
        }

        private void SetFlyMode(bool enabled)
        {
            if (_flyModeEnabled == enabled) return;
            ResolveReferences();
            _flyModeEnabled = enabled;

            if (playerTarget == null)
            {
                _flyModeEnabled = false;
                return;
            }

            if (_flyModeEnabled)
            {
                if (_ragdollController != null && _ragdollController.IsRagdollActive)
                {
                    _ragdollController.ExitRagdollForRespawn();
                }
                if (_knockbackReceiver != null) _knockbackReceiver.ClearKnockback();
                ZeroAllRigidbodies(playerTarget);

                if (_parkourController != null) _parkourController.enabled = false;
                if (_characterController != null) _characterController.enabled = false;

                Debug.Log("[FlyMode] 飛行模式已開啟 (ON) - WASD 移動 / Space 上升 / LeftCtrl 下降 / Shift 加速 / F 關閉", this);
            }
            else
            {
                ZeroAllRigidbodies(playerTarget);
                if (chunkStreamer != null)
                {
                    chunkStreamer.RefreshChunksForAltitude(playerTarget.position.y);
                    Physics.SyncTransforms();
                }

                if (_characterController != null) _characterController.enabled = true;
                if (_parkourController != null)
                {
                    _parkourController.enabled = true;
                    _parkourController.TeleportTo(playerTarget.position, playerTarget.rotation);
                }

                Debug.Log("[FlyMode] 飛行模式已關閉 (OFF)", this);
            }
        }

        private void TrackLastSafeGroundedPose()
        {
            if (playerTarget == null || _flyModeEnabled) return;
            if (_ragdollController != null && (_ragdollController.IsRagdollActive || _ragdollController.IsGettingUp)) return;

            bool isGrounded = (_parkourController != null && _parkourController.IsGrounded) ||
                              (_characterController != null && _characterController.enabled && _characterController.isGrounded);

            if (isGrounded && playerTarget.position.y > -5f)
            {
                _lastSafeGroundPos = playerTarget.position + Vector3.up * 0.45f;
                _lastSafeGroundRot = playerTarget.rotation;
                _hasLastSafeGroundPose = true;
            }
        }

        /// <summary>
        /// 供 KillZone 在無敵模式開啟時呼叫：免疫掉落死亡，自動傳回最後踩過的平台或當前存檔點。
        /// </summary>
        public bool TryGodModeRecoverFromKillZone()
        {
            if (!_godModeEnabled) return false;
            ResolveReferences();
            if (playerTarget == null) return false;

            if (_hasLastSafeGroundPose)
            {
                ExecuteSafeTeleport(_lastSafeGroundPos, _lastSafeGroundRot);
                Debug.Log($"[GodMode] 已免疫 World_KillZone 掉落死亡，自動傳回最後踩過的安全平台 ({_lastSafeGroundPos})", this);
                return true;
            }

            if (_respawnHandler != null)
            {
                _respawnHandler.Respawn();
                Debug.Log("[GodMode] 已免疫 World_KillZone 掉落死亡，自動傳回當前存檔點。", this);
                return true;
            }

            return false;
        }

        private void UpdateFlyModeMovement()
        {
            if (playerTarget == null) return;

            ReadFlyInput(out float moveX, out float moveZ, out float moveY, out bool boost);

            Camera cam = Camera.main;
            Vector3 camFwd = cam != null ? cam.transform.forward : playerTarget.forward;
            Vector3 camRight = cam != null ? cam.transform.right : playerTarget.right;
            camFwd.y = 0f;
            camRight.y = 0f;
            if (camFwd.sqrMagnitude > 0.0001f) camFwd.Normalize(); else camFwd = Vector3.forward;
            if (camRight.sqrMagnitude > 0.0001f) camRight.Normalize(); else camRight = Vector3.right;

            Vector3 horizDir = camFwd * moveZ + camRight * moveX;
            if (horizDir.sqrMagnitude > 1f) horizDir.Normalize();

            float speed = boost ? flyBoostSpeed : flyMoveSpeed;
            Vector3 moveDelta = (horizDir + Vector3.up * moveY) * (speed * Time.unscaledDeltaTime);

            if (moveDelta.sqrMagnitude > 0.000001f)
            {
                playerTarget.position += moveDelta;
                if (horizDir.sqrMagnitude > 0.01f)
                {
                    Quaternion targetYaw = Quaternion.LookRotation(horizDir, Vector3.up);
                    playerTarget.rotation = Quaternion.Slerp(playerTarget.rotation, targetYaw, 10f * Time.unscaledDeltaTime);
                }

                if (chunkStreamer != null)
                {
                    chunkStreamer.RefreshChunksForAltitude(playerTarget.position.y);
                }
            }
        }

        public void ForceExitFlyModeForMenu()
        {
            if (_flyModeEnabled)
            {
                SetFlyMode(false);
            }
        }

        private void OnGUI()
        {
            if (!IsDebugTeleportAllowed() || !GameFlowManager.AllowGameplayHotkeys || (!_godModeEnabled && !_flyModeEnabled))
            {
                return;
            }

            EnsureOverlayStyles();

            float bannerW = 460f;
            float bannerH = 34f;
            float x = (Screen.width - bannerW) * 0.5f;
            float y = 14f;

            if (_godModeEnabled)
            {
                Rect bgRect = new Rect(x, y, bannerW, bannerH);
                Color prevColor = GUI.color;
                GUI.color = new Color(0.65f, 0.06f, 0.06f, 0.86f);
                GUI.DrawTexture(bgRect, Texture2D.whiteTexture);
                GUI.color = prevColor;

                GUI.Label(bgRect, "[無敵模式 ON - 按 G 關閉]", _godBannerStyle);
                y += bannerH + 6f;
            }

            if (_flyModeEnabled)
            {
                Rect bgRect = new Rect(x, y, bannerW, bannerH);
                Color prevColor = GUI.color;
                GUI.color = new Color(0.05f, 0.25f, 0.55f, 0.86f);
                GUI.DrawTexture(bgRect, Texture2D.whiteTexture);
                GUI.color = prevColor;

                GUI.Label(bgRect, "[飛行模式 ON - WASD / Space升 / Ctrl降 / Shift加速 | 按 F 關閉]", _flyBannerStyle);
                y += bannerH + 6f;
            }

            // 踩踏與貼身物件即時抓鬼 HUD（Ground + Overlap）
            float panelW = Mathf.Min(Screen.width - 24f, 820f);
            float panelX = (Screen.width - panelW) * 0.5f;
            float panelH = 66f;
            Rect infoBg = new Rect(panelX, y, panelW, panelH);

            Color prevInfoColor = GUI.color;
            GUI.color = new Color(0.05f, 0.06f, 0.09f, 0.84f);
            GUI.DrawTexture(infoBg, Texture2D.whiteTexture);
            GUI.color = prevInfoColor;

            Rect groundRect = new Rect(panelX + 10f, y + 5f, panelW - 20f, 28f);
            Rect overlapRect = new Rect(panelX + 10f, y + 33f, panelW - 20f, 28f);

            Color prevContentColor = GUI.contentColor;
            GUI.contentColor = _debugGroundIsInvisible
                ? new Color(1f, 0.42f, 0.35f, 1f)
                : new Color(0.75f, 1f, 0.72f, 1f);
            GUI.Label(groundRect, _debugGroundInfo, _inspectorTextStyle);

            GUI.contentColor = _debugHasOverlapIssue
                ? new Color(1f, 0.80f, 0.25f, 1f)
                : new Color(0.78f, 0.86f, 0.94f, 1f);
            GUI.Label(overlapRect, _debugOverlapInfo, _inspectorTextStyle);
            GUI.contentColor = prevContentColor;
        }

        private void EnsureOverlayStyles()
        {
            if (_godBannerStyle == null)
            {
                _godBannerStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 18,
                    fontStyle = FontStyle.Bold
                };
                _godBannerStyle.normal.textColor = new Color(1f, 0.92f, 0.15f, 1f);
            }

            if (_flyBannerStyle == null)
            {
                _flyBannerStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 15,
                    fontStyle = FontStyle.Bold
                };
                _flyBannerStyle.normal.textColor = new Color(0.72f, 0.96f, 1f, 1f);
            }

            if (_inspectorTextStyle == null)
            {
                _inspectorTextStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    clipping = TextClipping.Clip
                };
                _inspectorTextStyle.normal.textColor = Color.white;
            }
        }

        private void UpdateCollisionDebugProbe()
        {
            if (Time.unscaledTime < _nextDebugProbeTime) return;
            _nextDebugProbeTime = Time.unscaledTime + 0.08f;

            Vector3 playerPos = playerTarget.position;
            float capsuleHeight = _characterController != null ? Mathf.Max(0.8f, _characterController.height) : 1.8f;
            float capsuleRadius = _characterController != null ? Mathf.Max(0.2f, _characterController.radius) : 0.38f;
            Vector3 capsuleCenterWorld = _characterController != null
                ? playerTarget.TransformPoint(_characterController.center)
                : playerPos + Vector3.up * (capsuleHeight * 0.5f);

            // 1. Ground 探測：從角色腳上方往下發射射線（抓空氣地板與目前踩踏的 Collider 完整路徑）
            Vector3 rayOrigin = playerPos + Vector3.up * 0.45f;
            RaycastHit[] rayHits = Physics.RaycastAll(rayOrigin, Vector3.down, 4.5f, ~0, QueryTriggerInteraction.Ignore);
            bool foundGround = false;
            RaycastHit bestHit = default;
            float bestDist = float.PositiveInfinity;

            for (int i = 0; i < rayHits.Length; i++)
            {
                Collider c = rayHits[i].collider;
                if (c == null || IsDescendantOf(c.transform, playerTarget)) continue;
                if (rayHits[i].distance < bestDist)
                {
                    bestDist = rayHits[i].distance;
                    bestHit = rayHits[i];
                    foundGround = true;
                }
            }

            if (!foundGround)
            {
                RaycastHit[] sphereHits = Physics.SphereCastAll(rayOrigin, capsuleRadius * 0.65f, Vector3.down, 3.0f, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < sphereHits.Length; i++)
                {
                    Collider c = sphereHits[i].collider;
                    if (c == null || IsDescendantOf(c.transform, playerTarget)) continue;
                    if (sphereHits[i].distance < bestDist)
                    {
                        bestDist = sphereHits[i].distance;
                        bestHit = sphereHits[i];
                        foundGround = true;
                    }
                }
            }

            if (foundGround && bestHit.collider != null)
            {
                Collider gc = bestHit.collider;
                string fullPath = GetHierarchyPath(gc.transform);
                bool hasVisibleRenderer = HasEnabledRendererOnSelf(gc.transform);
                _debugGroundIsInvisible = !hasVisibleRenderer;
                string visTag = hasVisibleRenderer ? GetShortColliderTag(gc) : $"{GetShortColliderTag(gc)} | INVISIBLE";
                float footGap = bestHit.point.y - playerPos.y;
                _debugGroundInfo = $"Ground (Y={playerPos.y:F1}m): {fullPath} [{visTag}] (dY={footGap:+0.00;-0.00}m)";
            }
            else
            {
                _debugGroundIsInvisible = false;
                _debugGroundInfo = $"Ground (Y={playerPos.y:F1}m): (Air / 4.5m 內無地板)";
            }

            // 2. Overlap 探測：檢查角色身體 Capsule 當前重疊／穿模的實體 Collider，以及貼身但無 Collider 的可見網格
            float halfCyl = Mathf.Max(0.05f, capsuleHeight * 0.5f - capsuleRadius);
            Vector3 pTop = capsuleCenterWorld + Vector3.up * halfCyl;
            Vector3 pBottom = capsuleCenterWorld - Vector3.up * Mathf.Max(0.02f, halfCyl - 0.14f);

            var overlapItems = new List<string>(6);
            var seenTransforms = new HashSet<Transform>();

            Collider[] bodyHits = Physics.OverlapCapsule(pBottom, pTop, capsuleRadius + 0.10f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < bodyHits.Length; i++)
            {
                Collider c = bodyHits[i];
                if (c == null || IsDescendantOf(c.transform, playerTarget)) continue;
                if (!seenTransforms.Add(c.transform)) continue;

                overlapItems.Add($"{GetCompactPath(c.transform)} [{GetShortColliderTag(c)}]");
                if (overlapItems.Count >= 4) break;
            }

            // 定期刷新場景中「可見但完全沒有啟用非 Trigger Collider」的網格快取，精準偵測會穿透的模型
            if (Time.unscaledTime >= _nextNoColMeshCacheTime)
            {
                RefreshNoColliderMeshCache();
                _nextNoColMeshCacheTime = Time.unscaledTime + 1.5f;
            }

            Bounds probeWorldBounds = new Bounds(capsuleCenterWorld, new Vector3(capsuleRadius * 2f + 0.7f, capsuleHeight + 0.5f, capsuleRadius * 2f + 0.7f));
            for (int i = 0; i < _cachedNoColliderMeshes.Count && overlapItems.Count < 5; i++)
            {
                MeshFilter mf = _cachedNoColliderMeshes[i];
                if (mf == null || mf.sharedMesh == null || !mf.gameObject.activeInHierarchy) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                if (!mr.bounds.Intersects(probeWorldBounds)) continue;

                // 以 Local Space 精準 OBB 距離檢查，避免旋轉大樓 World AABB 誤報
                Vector3 localCenter = mf.transform.InverseTransformPoint(capsuleCenterWorld);
                Vector3 localClosest = mf.sharedMesh.bounds.ClosestPoint(localCenter);
                Vector3 worldClosest = mf.transform.TransformPoint(localClosest);
                if (Vector3.Distance(worldClosest, capsuleCenterWorld) <= capsuleRadius + 0.40f)
                {
                    if (seenTransforms.Add(mf.transform))
                    {
                        overlapItems.Add($"[NO-COL MESH] {GetCompactPath(mf.transform)}");
                    }
                }
            }

            _debugHasOverlapIssue = overlapItems.Count > 0;
            _debugOverlapInfo = overlapItems.Count > 0
                ? "Overlap: " + string.Join("  |  ", overlapItems)
                : "Overlap: (None)";
        }

        private void RefreshNoColliderMeshCache()
        {
            _cachedNoColliderMeshes.Clear();
            MeshRenderer[] renderers = FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr == null || !mr.enabled) continue;
                if (playerTarget != null && IsDescendantOf(mr.transform, playerTarget)) continue;

                MeshFilter mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                Collider[] cols = mr.GetComponents<Collider>();
                bool hasSolidCol = false;
                for (int c = 0; c < cols.Length; c++)
                {
                    if (cols[c] != null && cols[c].enabled && !cols[c].isTrigger)
                    {
                        hasSolidCol = true;
                        break;
                    }
                }

                if (!hasSolidCol)
                {
                    _cachedNoColliderMeshes.Add(mf);
                }
            }
        }

        private static bool HasEnabledRendererOnSelf(Transform tr)
        {
            if (tr == null) return false;
            Renderer r = tr.GetComponent<Renderer>();
            return r != null && r.enabled;
        }

        private static string GetShortColliderTag(Collider col)
        {
            if (col is BoxCollider) return "BoxCol";
            if (col is MeshCollider) return "MeshCol";
            if (col is CapsuleCollider) return "CapCol";
            if (col is SphereCollider) return "SphCol";
            return col != null ? col.GetType().Name : "Col";
        }

        private static bool IsDescendantOf(Transform child, Transform ancestor)
        {
            if (child == null || ancestor == null) return false;
            Transform cur = child;
            while (cur != null)
            {
                if (cur == ancestor) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static string GetHierarchyPath(Transform t)
        {
            if (t == null) return "(null)";
            var stack = new Stack<string>();
            Transform cur = t;
            while (cur != null)
            {
                stack.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", stack);
        }

        private static string GetCompactPath(Transform t)
        {
            if (t == null) return "(null)";
            if (t.parent != null && t.parent.parent != null)
            {
                return $"{t.parent.parent.name}/{t.parent.name}/{t.name}";
            }
            return t.parent != null ? $"{t.parent.name}/{t.name}" : t.name;
        }

        private static bool WasKeyPressedThisFrame(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (key == KeyCode.G) return kb.gKey.wasPressedThisFrame;
                if (key == KeyCode.F) return kb.fKey.wasPressedThisFrame;
                if (key == KeyCode.R) return kb.rKey.wasPressedThisFrame;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            return Input.GetKeyDown(key);
#else
            return false;
#endif
        }

        private static void ReadFlyInput(out float moveX, out float moveZ, out float moveY, out bool boost)
        {
            moveX = 0f;
            moveZ = 0f;
            moveY = 0f;
            boost = false;

#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) moveX += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) moveX -= 1f;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) moveZ += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) moveZ -= 1f;
                if (kb.spaceKey.isPressed) moveY += 1f;
                if (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed) moveY -= 1f;
                boost = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                return;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) moveX += 1f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) moveX -= 1f;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) moveZ += 1f;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) moveZ -= 1f;
            if (Input.GetKey(KeyCode.Space)) moveY += 1f;
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) moveY -= 1f;
            boost = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif
        }

        public bool IsDebugTeleportAllowed()
        {
            if (!enableDebugTeleport)
            {
                return false;
            }

            if (onlyInEditorOrDevelopmentBuild)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return true;
#else
                return Application.isEditor || Debug.isDebugBuild;
#endif
            }

            return true;
        }

        [ContextMenu("Teleport To Start (0)")]
        public void TeleportToStart()
        {
            ResolveReferences();
            if (playerTarget == null)
            {
                Debug.LogWarning("[DebugTeleport] 找不到 Player_RagdollTest，無法瞬移回起點。", this);
                return;
            }

            Vector3 targetPos;
            Quaternion targetRot;

            if (startingPlaza != null)
            {
                float surfaceY = startingPlaza.position.y;
                Collider plazaCol = startingPlaza.GetComponentInChildren<Collider>();
                if (plazaCol != null)
                {
                    surfaceY = plazaCol.bounds.max.y;
                }

                targetPos = new Vector3(startingPlaza.position.x, surfaceY + teleportHeightOffset, startingPlaza.position.z);
                targetRot = _respawnHandler != null ? _respawnHandler.InitialSpawnRotation : Quaternion.identity;
            }
            else if (_respawnHandler != null)
            {
                targetPos = _respawnHandler.InitialSpawnPosition + Vector3.up * teleportHeightOffset;
                targetRot = _respawnHandler.InitialSpawnRotation;
            }
            else
            {
                targetPos = new Vector3(0f, teleportHeightOffset, 0f);
                targetRot = Quaternion.identity;
            }

            ExecuteSafeTeleport(targetPos, targetRot);

            if (_respawnHandler != null)
            {
                _respawnHandler.ResetCheckpointProgressOnly();
            }

            if (hud != null)
            {
                hud.SyncCheckpointFromDebugTeleport(null, "[測試瞬移] 已傳送至起點（StartingPlaza_0m）");
            }

            Debug.Log($"[DebugTeleport] 已傳送至起點 StartingPlaza_0m ({targetPos})", this);
        }

        public void TeleportToCheckpoint(int checkpointIndex)
        {
            ResolveReferences();
            if (playerTarget == null)
            {
                Debug.LogWarning($"[DebugTeleport] 找不到 Player_RagdollTest，無法瞬移至存檔點 {checkpointIndex}。", this);
                return;
            }

            if (_sortedCheckpoints.Count == 0)
            {
                DiscoverCheckpoints();
            }

            CheckpointZone zone = FindCheckpointForSlot(checkpointIndex);
            if (zone == null)
            {
                DiscoverCheckpoints();
                zone = FindCheckpointForSlot(checkpointIndex);
            }

            if (zone == null)
            {
                Debug.LogWarning($"[DebugTeleport] 找不到第 {checkpointIndex} 個存檔點（目前場景偵測到 {_sortedCheckpoints.Count} 個 CheckpointZone）。", this);
                return;
            }

            zone.GetSpawnPose(out Vector3 cpSpawnPos, out Quaternion cpSpawnRot);
            Vector3 targetPos = zone.transform.position + Vector3.up * teleportHeightOffset;

            ExecuteSafeTeleport(targetPos, cpSpawnRot);

            if (_respawnHandler != null)
            {
                _respawnHandler.ForceSetCheckpoint(zone, cpSpawnPos, cpSpawnRot);
            }

            if (hud != null)
            {
                hud.SyncCheckpointFromDebugTeleport(zone, $"[測試瞬移] 已傳送至存檔點 {checkpointIndex}（{zone.name}）");
            }

            Debug.Log($"[DebugTeleport] 已傳送至存檔點 {checkpointIndex} ({targetPos})", this);
        }

        private void ExecuteSafeTeleport(Vector3 targetPos, Quaternion targetRot)
        {
            // 若目前處於飛行模式，瞬移前先恢復控制器狀態，確保 0~6 瞬移與 R 重生不衝突
            if (_flyModeEnabled)
            {
                SetFlyMode(false);
            }

            // 1. 先喚醒目標高度的 Chunk，確保腳下安全平台已啟用並同步碰撞體
            if (chunkStreamer != null)
            {
                chunkStreamer.RefreshChunksForAltitude(targetPos.y);
                Physics.SyncTransforms();
            }

            // 2. 若角色正處於布娃娃或起身過渡中，先乾淨恢復站立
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

            // 3. 清除擊飛殘留速度與所有剛體速度，避免帶著慣性飛出去
            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ResetKnockback();
            }

            ZeroAllRigidbodies(playerTarget);

            // 4. 暫時停用 CharacterController 後執行安全傳送
            bool shouldEnableCc = _characterController != null;
            if (_characterController != null && _characterController.enabled)
            {
                _characterController.enabled = false;
            }

            if (_parkourController != null)
            {
                _parkourController.TeleportTo(targetPos, targetRot);
            }
            else
            {
                playerTarget.SetPositionAndRotation(targetPos, targetRot);
                Physics.SyncTransforms();
            }

            ZeroAllRigidbodies(playerTarget);

            if (shouldEnableCc && !_characterController.enabled)
            {
                _characterController.enabled = true;
            }
        }

        private void ResolveReferences()
        {
            if (hud == null)
            {
                hud = GetComponent<OnlyUpHUD>() ?? FindFirstObjectByType<OnlyUpHUD>();
            }

            if (chunkStreamer == null)
            {
                chunkStreamer = GetComponent<HeightChunkStreamer>() ?? FindFirstObjectByType<HeightChunkStreamer>();
            }

            if (startingPlaza == null)
            {
                GameObject plazaObj = GameObject.Find("StartingPlaza_0m");
                if (plazaObj != null)
                {
                    startingPlaza = plazaObj.transform;
                }
            }

            if (playerTarget == null)
            {
                if (hud != null && hud.playerTarget != null)
                {
                    playerTarget = hud.playerTarget;
                }
                else
                {
                    PlayerRespawnHandler foundRespawn = FindFirstObjectByType<PlayerRespawnHandler>();
                    if (foundRespawn != null)
                    {
                        playerTarget = foundRespawn.transform;
                    }
                    else
                    {
                        GameObject byName = GameObject.Find("Player_RagdollTest") ?? GameObject.FindWithTag("Player");
                        if (byName != null)
                        {
                            playerTarget = byName.transform;
                        }
                    }
                }
            }

            if (playerTarget != null)
            {
                if (_respawnHandler == null) _respawnHandler = playerTarget.GetComponent<PlayerRespawnHandler>();
                if (_ragdollController == null) _ragdollController = playerTarget.GetComponent<PlayerRagdollController>();
                if (_parkourController == null) _parkourController = playerTarget.GetComponent<ThirdPersonParkourController>();
                if (_knockbackReceiver == null) _knockbackReceiver = playerTarget.GetComponent<PlayerKnockbackReceiver>();
                if (_characterController == null) _characterController = playerTarget.GetComponent<CharacterController>();
            }
        }

        private void DiscoverCheckpoints()
        {
            _checkpointsByOrder.Clear();
            _sortedCheckpoints.Clear();

            CheckpointZone[] zones = FindObjectsByType<CheckpointZone>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < zones.Length; i++)
            {
                CheckpointZone zone = zones[i];
                if (zone == null || zone.gameObject.scene != gameObject.scene)
                {
                    continue;
                }

                _sortedCheckpoints.Add(zone);
                if (zone.CheckpointOrder > 0 && !_checkpointsByOrder.ContainsKey(zone.CheckpointOrder))
                {
                    _checkpointsByOrder.Add(zone.CheckpointOrder, zone);
                }
            }

            _sortedCheckpoints.Sort((a, b) => a.CheckpointOrder.CompareTo(b.CheckpointOrder));
        }

        private CheckpointZone FindCheckpointForSlot(int slot)
        {
            if (_checkpointsByOrder.TryGetValue(slot, out CheckpointZone exactZone) && exactZone != null)
            {
                return exactZone;
            }

            int idx = slot - 1;
            if (idx >= 0 && idx < _sortedCheckpoints.Count)
            {
                return _sortedCheckpoints[idx];
            }

            return null;
        }

        private static void ZeroAllRigidbodies(Transform root)
        {
            if (root == null) return;

            Rigidbody[] rigidbodies = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rigidbodies.Length; i++)
            {
                Rigidbody rb = rigidbodies[i];
                if (rb == null || rb.isKinematic)
                {
                    continue;
                }

#if UNITY_6000_0_OR_NEWER
                rb.linearVelocity = Vector3.zero;
#else
                rb.velocity = Vector3.zero;
#endif
                rb.angularVelocity = Vector3.zero;
            }
        }

        private static int ReadPressedTeleportSlot()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.digit0Key.wasPressedThisFrame || kb.numpad0Key.wasPressedThisFrame) return 0;
                if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) return 1;
                if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) return 2;
                if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) return 3;
                if (kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame) return 4;
                if (kb.digit5Key.wasPressedThisFrame || kb.numpad5Key.wasPressedThisFrame) return 5;
                if (kb.digit6Key.wasPressedThisFrame || kb.numpad6Key.wasPressedThisFrame) return 6;
                return -1;
            }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            if (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.Keypad0)) return 0;
            if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) return 1;
            if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) return 2;
            if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) return 3;
            if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4)) return 4;
            if (Input.GetKeyDown(KeyCode.Alpha5) || Input.GetKeyDown(KeyCode.Keypad5)) return 5;
            if (Input.GetKeyDown(KeyCode.Alpha6) || Input.GetKeyDown(KeyCode.Keypad6)) return 6;
#endif

            return -1;
        }
    }
}
