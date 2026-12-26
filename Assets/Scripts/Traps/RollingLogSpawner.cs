using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Periodically spawns RollingLog prefabs along transform.forward with lifetime auto-cleanup,
    /// max active log cap, and a clear 3D Scene-view direction & width Gizmo arrow for easy ramp alignment.
    /// </summary>
    public class RollingLogSpawner : MonoBehaviour
    {
        [Header("Prefab & Origin")]
        [Tooltip("RollingLog prefab to spawn (lives in Assets/Prefabs/Traps/_Internal/RollingLog.prefab).")]
        [SerializeField] private GameObject rollingLogPrefab;

        [Tooltip("Optional custom spawn transform (defaults to this GameObject's transform).")]
        [SerializeField] private Transform spawnPoint;

        [Header("Spawn Timing & Limits")]
        [Tooltip("Interval (seconds) between each spawned rolling log (5~6s recommended).")]
        [Min(0.2f)]
        [SerializeField] private float spawnInterval = 5.5f;

        [Tooltip("Initial delay / Phase Offset (seconds) before spawning the first log.")]
        [Min(0f)]
        [SerializeField] private float initialDelay = 0.5f;

        [Tooltip("Auto-destroy lifetime (seconds) for each spawned rolling log (5~6s recommended).")]
        [Min(0.5f)]
        [SerializeField] private float logLifetime = 5.5f;

        [Tooltip("Maximum number of logs allowed alive simultaneously from this spawner.")]
        [Min(1)]
        [SerializeField] private int maxActiveLogs = 2;

        [Header("Performance & Distance Culling")]
        [Tooltip("Only spawn rolling logs when the Player (Tag='Player') is within this distance (meters).")]
        [Min(5f)]
        [SerializeField] private float activationDistance = 55f;

        [Tooltip("Destroy spawned logs immediately once they drop this many meters below the spawner Y.")]
        [Min(2f)]
        [SerializeField] private float maxDropBelowSpawner = 12f;

        [Header("Log Width & Speed Override")]
        [Tooltip("Target axial width (meters) of spawned logs. Default 4.75m covers ~95% of 5m TrapRamp_LogSlope_5x16.")]
        [Min(1.5f)]
        [SerializeField] private float targetLogWidth = 4.75f;

        [Tooltip("Override initial rolling speed (m/s). Set <= 0 to use RollingLog prefab default (6.5 m/s).")]
        [SerializeField] private float overrideRollSpeed = -1f;

        [Header("Scene Gizmo Preview")]
        [SerializeField] private float gizmoArrowLength = 3.2f;
        [SerializeField] private float gizmoLogWidth = 4.75f;

        [Header("Debug & Events")]
        [SerializeField] private bool enableDebugLog = false;
        public UnityEvent<GameObject> onLogSpawned;

        private readonly List<GameObject> _activeLogs = new List<GameObject>();
        private Transform _cachedPlayer;
        private float _playerSearchCooldown;
        private float _timer;
        private bool _firstSpawnDone;

        public GameObject RollingLogPrefab => rollingLogPrefab;
        public float SpawnInterval { get => spawnInterval; set => spawnInterval = Mathf.Max(0.2f, value); }
        public float InitialDelay { get => initialDelay; set => initialDelay = Mathf.Max(0f, value); }
        public float LogLifetime { get => logLifetime; set => logLifetime = Mathf.Max(0.5f, value); }
        public int MaxActiveLogs { get => maxActiveLogs; set => maxActiveLogs = Mathf.Max(1, value); }
        public float ActivationDistance { get => activationDistance; set => activationDistance = Mathf.Max(5f, value); }
        public float MaxDropBelowSpawner { get => maxDropBelowSpawner; set => maxDropBelowSpawner = Mathf.Max(2f, value); }
        public float TargetLogWidth { get => targetLogWidth; set { targetLogWidth = Mathf.Clamp(value, 1.5f, 12.0f); gizmoLogWidth = targetLogWidth; } }
        public float OverrideRollSpeed { get => overrideRollSpeed; set => overrideRollSpeed = value; }

        public void SetRollingLogPrefab(GameObject prefab)
        {
            rollingLogPrefab = prefab;
        }

        private void Update()
        {
            if (rollingLogPrefab == null)
                return;

            PruneDestroyedLogs();

            // 距離啟動（Distance Culling）：玩家距離生成器超過 activationDistance 時暫停生成
            if (!IsPlayerWithinActivationDistance())
                return;

            _timer += Time.deltaTime;
            float wait = _firstSpawnDone ? spawnInterval : initialDelay;
            if (_timer >= wait)
            {
                _timer = 0f;
                _firstSpawnDone = true;

                if (_activeLogs.Count < maxActiveLogs)
                {
                    SpawnOne();
                }
            }
        }

        private bool IsPlayerWithinActivationDistance()
        {
            if (activationDistance <= 0f) return true;

            if (_cachedPlayer == null || !_cachedPlayer.gameObject.activeInHierarchy)
            {
                _playerSearchCooldown -= Time.deltaTime;
                if (_playerSearchCooldown <= 0f)
                {
                    _playerSearchCooldown = 0.75f;
                    GameObject playerObj = GameObject.FindWithTag("Player");
                    if (playerObj != null) _cachedPlayer = playerObj.transform;
                }
            }

            if (_cachedPlayer == null) return false;

            Transform origin = spawnPoint != null ? spawnPoint : transform;
            float sqrDist = (_cachedPlayer.position - origin.position).sqrMagnitude;
            return sqrDist <= (activationDistance * activationDistance);
        }

        public GameObject SpawnOne()
        {
            if (rollingLogPrefab == null) return null;

            Transform origin = spawnPoint != null ? spawnPoint : transform;
            GameObject instance = Instantiate(rollingLogPrefab, origin.position, origin.rotation);
            _activeLogs.Add(instance);

            float minDestroyY = origin.position.y - Mathf.Max(2f, maxDropBelowSpawner);
            RollingLogTrap logTrap = instance.GetComponent<RollingLogTrap>();
            if (logTrap != null)
            {
                if (overrideRollSpeed > 0f)
                {
                    logTrap.RollSpeed = overrideRollSpeed;
                }
                logTrap.InitializeFromSpawner(origin.forward, logLifetime, minDestroyY, targetLogWidth);
            }
            else if (logLifetime > 0f)
            {
                Destroy(instance, logLifetime);
            }

            if (enableDebugLog)
            {
                Debug.Log($"[RollingLogSpawner] Spawned '{instance.name}' ({_activeLogs.Count}/{maxActiveLogs}).", this);
            }

            onLogSpawned?.Invoke(instance);
            return instance;
        }

        private void PruneDestroyedLogs()
        {
            for (int i = _activeLogs.Count - 1; i >= 0; i--)
            {
                if (_activeLogs[i] == null)
                {
                    _activeLogs.RemoveAt(i);
                }
            }
        }

        private void OnDrawGizmos()
        {
            Transform origin = spawnPoint != null ? spawnPoint : transform;
            Vector3 pos = origin.position;
            Vector3 fwd = origin.forward;
            Vector3 right = origin.right;
            Vector3 up = origin.up;

            // Spawn origin marker & rolling width guide
            Gizmos.color = new Color(1.0f, 0.55f, 0.08f, 0.95f);
            Gizmos.DrawWireSphere(pos, 0.36f);
            Gizmos.DrawLine(pos - right * (gizmoLogWidth * 0.5f), pos + right * (gizmoLogWidth * 0.5f));

            // Main launch direction arrow shaft (+Z / transform.forward)
            Vector3 tip = pos + fwd * gizmoArrowLength;
            Gizmos.color = new Color(1.0f, 0.85f, 0.1f, 1.0f);
            Gizmos.DrawLine(pos, tip);

            // 3D arrowhead wings (visible from top, side, and perspective views)
            float headLen = Mathf.Min(0.75f, gizmoArrowLength * 0.3f);
            Vector3 backDir = -fwd * headLen;
            Gizmos.DrawLine(tip, tip + backDir + right * (headLen * 0.55f));
            Gizmos.DrawLine(tip, tip + backDir - right * (headLen * 0.55f));
            Gizmos.DrawLine(tip, tip + backDir + up * (headLen * 0.45f));
            Gizmos.DrawLine(tip, tip + backDir - up * (headLen * 0.45f));

            // Subtle lane boundary preview lines
            Gizmos.color = new Color(1.0f, 0.55f, 0.08f, 0.35f);
            Vector3 leftStart = pos - right * (gizmoLogWidth * 0.5f);
            Vector3 rightStart = pos + right * (gizmoLogWidth * 0.5f);
            Gizmos.DrawLine(leftStart, leftStart + fwd * gizmoArrowLength);
            Gizmos.DrawLine(rightStart, rightStart + fwd * gizmoArrowLength);
        }
    }
}
