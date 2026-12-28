using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Serialization;
using OnlyUp;
using ParkourTraps.Player;

/// <summary>
/// Manages player checkpoint activation and safe respawning on the player root (e.g. Player_RagdollTest).
/// </summary>
[DisallowMultipleComponent]
public class PlayerRespawnHandler : MonoBehaviour
{
    [Header("Spawn Settings")]
    [Tooltip("Optional initial spawn point. If left empty, the player's starting position and rotation are recorded.")]
    [SerializeField] private Transform initialSpawnPoint;

    [Tooltip("Allow pressing R key at any time to respawn at the last triggered intermediate checkpoint (or start if none reached).")]
    [FormerlySerializedAs("enableRespawnHotkey")]
    [SerializeField] private bool allowManualRespawnHotkey = true;

    [Header("Optional VFX")]
    [Tooltip("Optional VFX prefab spawned at the player's respawn point when Respawn() runs.")]
    [SerializeField] private GameObject respawnFlashVfxPrefab;

    [Tooltip("Lifetime (s) before the spawned respawn flash VFX instance is destroyed.")]
    [Min(0.1f)]
    [SerializeField] private float vfxLifetime = 2.0f;

    [Header("Events")]
    public UnityEvent onEnterKillZone;
    public UnityEvent onRespawn;
    public UnityEvent<CheckpointZone> onCheckpointActivated;

    private CharacterController _characterController;
    private ThirdPersonParkourController _parkourController;
    private PlayerRagdollController _ragdollController;
    private HeightChunkStreamer _chunkStreamer;

    private Vector3 _initialSpawnPosition;
    private Quaternion _initialSpawnRotation;
    private Vector3 _currentRespawnPosition;
    private Quaternion _currentRespawnRotation;
    private CheckpointZone _currentCheckpoint;
    private int highestCheckpointOrder = int.MinValue;
    private bool waitingForRespawn = false;

    public Vector3 InitialSpawnPosition => _initialSpawnPosition;
    public Quaternion InitialSpawnRotation => _initialSpawnRotation;
    public Vector3 CurrentRespawnPosition => _currentRespawnPosition;
    public Quaternion CurrentRespawnRotation => _currentRespawnRotation;
    public CheckpointZone ActiveCheckpoint => _currentCheckpoint;
    public CheckpointZone CurrentCheckpoint => _currentCheckpoint;
    public bool HasActivatedCheckpoint => _currentCheckpoint != null;
    public int HighestCheckpointOrder => highestCheckpointOrder;
    public bool IsWaitingForRespawn => waitingForRespawn;

    private void Awake()
    {
        _characterController = GetComponent<CharacterController>();
        _parkourController = GetComponent<ThirdPersonParkourController>();
        _ragdollController = GetComponent<PlayerRagdollController>();
        _chunkStreamer = FindFirstObjectByType<HeightChunkStreamer>();

        RecordInitialSpawnPose();
        _currentRespawnPosition = _initialSpawnPosition;
        _currentRespawnRotation = _initialSpawnRotation;
    }

    private void Update()
    {
        if (!GameFlowManager.AllowGameplayHotkeys)
        {
            return;
        }

        if ((waitingForRespawn || allowManualRespawnHotkey) && IsRespawnKeyPressed())
        {
            Respawn();
        }
    }

    private static bool IsRespawnKeyPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return UnityEngine.InputSystem.Keyboard.current?.rKey.wasPressedThisFrame == true;
#else
        return Input.GetKeyDown(KeyCode.R);
#endif
    }

    /// <summary>
    /// Marks the player as having entered a KillZone and waits for the R key to respawn.
    /// </summary>
    public void NotifyEnteredKillZone()
    {
        if (waitingForRespawn)
        {
            return;
        }

        waitingForRespawn = true;
        onEnterKillZone?.Invoke();
    }

    /// <summary>
    /// Activates a checkpoint only if its CheckpointOrder is strictly higher than the highest reached so far.
    /// </summary>
    public bool TryActivateCheckpoint(CheckpointZone zone, Vector3 spawnPos, Quaternion spawnRot)
    {
        if (zone == null)
        {
            return false;
        }

        if (zone.CheckpointOrder <= highestCheckpointOrder)
        {
            return false;
        }

        if (_currentCheckpoint != null && _currentCheckpoint != zone)
        {
            _currentCheckpoint.SetActiveVisual(false);
        }

        highestCheckpointOrder = zone.CheckpointOrder;
        _currentCheckpoint = zone;
        _currentRespawnPosition = spawnPos;
        _currentRespawnRotation = spawnRot;

        zone.SetActiveVisual(true);
        Debug.Log($"[PlayerRespawnHandler] 已更新 currentCheckpoint -> '{zone.name}' (Order={zone.CheckpointOrder})，重生座標：{_currentRespawnPosition}", this);
        onCheckpointActivated?.Invoke(zone);
        return true;
    }

    /// <summary>
    /// Force-sets the active checkpoint regardless of progression order (used by debug teleporters for forward/backward testing).
    /// </summary>
    public void ForceSetCheckpoint(CheckpointZone zone, Vector3 spawnPos, Quaternion spawnRot)
    {
        if (zone == null)
        {
            return;
        }

        if (_currentCheckpoint != null && _currentCheckpoint != zone)
        {
            _currentCheckpoint.SetActiveVisual(false);
        }

        waitingForRespawn = false;
        highestCheckpointOrder = zone.CheckpointOrder;
        _currentCheckpoint = zone;
        _currentRespawnPosition = spawnPos;
        _currentRespawnRotation = spawnRot;

        zone.SetActiveVisual(true);
        onCheckpointActivated?.Invoke(zone);
    }

    /// <summary>
    /// Clears checkpoint progress back to the initial spawn point without triggering an extra Respawn() call.
    /// </summary>
    public void ResetCheckpointProgressOnly()
    {
        if (initialSpawnPoint != null)
        {
            _initialSpawnPosition = initialSpawnPoint.position;
            _initialSpawnRotation = initialSpawnPoint.rotation;
        }

        if (_currentCheckpoint != null)
        {
            _currentCheckpoint.SetActiveVisual(false);
            _currentCheckpoint = null;
        }

        waitingForRespawn = false;
        highestCheckpointOrder = int.MinValue;
        _currentRespawnPosition = _initialSpawnPosition;
        _currentRespawnRotation = _initialSpawnRotation;
    }

    /// <summary>
    /// Activates a checkpoint using a Transform directly.
    /// </summary>
    public bool TryActivateCheckpoint(Transform checkpointSpawn)
    {
        if (checkpointSpawn == null)
        {
            return false;
        }

        _currentCheckpoint = null;
        _currentRespawnPosition = checkpointSpawn.position;
        _currentRespawnRotation = checkpointSpawn.rotation;
        Debug.Log($"[PlayerRespawnHandler] 已更新重生點 Transform -> '{checkpointSpawn.name}'，重生座標：{_currentRespawnPosition}", this);
        return true;
    }

    /// <summary>
    /// Safely teleports the player back to the current respawn position and rotation.
    /// </summary>
    [ContextMenu("Respawn Now")]
    public void Respawn()
    {
        waitingForRespawn = false;

        string targetLabel = _currentCheckpoint != null
            ? $"{_currentCheckpoint.name} (Order={_currentCheckpoint.CheckpointOrder})"
            : "起點 (尚未觸發中間存檔點)";
        Debug.Log($"[PlayerRespawnHandler] 按 R 重生 -> 目標存檔點：[{targetLabel}]，重生座標：{_currentRespawnPosition}", this);

        // 若目標存檔點位在高處 Chunk，先強制喚醒該高度區間的平台，避免傳送後踩空穿透
        if (_chunkStreamer == null)
        {
            _chunkStreamer = FindFirstObjectByType<HeightChunkStreamer>();
        }
        if (_chunkStreamer != null)
        {
            _chunkStreamer.RefreshChunksForAltitude(_currentRespawnPosition.y);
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

        bool shouldEnableCc = _characterController != null;
        if (_characterController != null && _characterController.enabled)
        {
            _characterController.enabled = false;
        }

        ZeroNonKinematicRigidbodies();

        if (_parkourController != null)
        {
            _parkourController.TeleportTo(_currentRespawnPosition, _currentRespawnRotation);
        }
        else
        {
            transform.SetPositionAndRotation(_currentRespawnPosition, _currentRespawnRotation);
            Physics.SyncTransforms();
        }

        if (shouldEnableCc && !_characterController.enabled)
        {
            _characterController.enabled = true;
        }

        if (respawnFlashVfxPrefab != null)
        {
            GameObject vfxInstance = Instantiate(
                respawnFlashVfxPrefab,
                _currentRespawnPosition,
                _currentRespawnRotation);
            Destroy(vfxInstance, vfxLifetime);
        }

        onRespawn?.Invoke();
    }

    /// <summary>
    /// Resets checkpoint progress back to the initial spawn point and respawns the player there.
    /// </summary>
    [ContextMenu("Reset To Start")]
    public void ResetToStart()
    {
        if (initialSpawnPoint != null)
        {
            _initialSpawnPosition = initialSpawnPoint.position;
            _initialSpawnRotation = initialSpawnPoint.rotation;
        }

        if (_currentCheckpoint != null)
        {
            _currentCheckpoint.SetActiveVisual(false);
            _currentCheckpoint = null;
        }

        highestCheckpointOrder = int.MinValue;
        _currentRespawnPosition = _initialSpawnPosition;
        _currentRespawnRotation = _initialSpawnRotation;

        Respawn();
    }

    private void RecordInitialSpawnPose()
    {
        if (initialSpawnPoint != null)
        {
            _initialSpawnPosition = initialSpawnPoint.position;
            _initialSpawnRotation = initialSpawnPoint.rotation;
        }
        else
        {
            _initialSpawnPosition = transform.position;
            _initialSpawnRotation = transform.rotation;
        }
    }

    private void ZeroNonKinematicRigidbodies()
    {
        Rigidbody[] rigidbodies = GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < rigidbodies.Length; i++)
        {
            Rigidbody rb = rigidbodies[i];
            if (rb == null || rb.isKinematic)
            {
                continue;
            }

            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
    }
}
