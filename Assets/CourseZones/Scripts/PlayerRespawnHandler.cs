using UnityEngine;
using UnityEngine.Events;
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

    [Header("Optional VFX")]
    [Tooltip("Optional VFX prefab spawned at the player's respawn point when Respawn() runs.")]
    [SerializeField] private GameObject respawnFlashVfxPrefab;

    [Tooltip("Lifetime (s) before the spawned respawn flash VFX instance is destroyed.")]
    [Min(0.1f)]
    [SerializeField] private float vfxLifetime = 2.0f;

    [Header("Events")]
    public UnityEvent onEnterKillZone;
    public UnityEvent onRespawn;

    private CharacterController _characterController;
    private ThirdPersonParkourController _parkourController;
    private PlayerRagdollController _ragdollController;

    private Vector3 _initialSpawnPosition;
    private Quaternion _initialSpawnRotation;
    private Vector3 _currentRespawnPosition;
    private Quaternion _currentRespawnRotation;
    private CheckpointZone _activeCheckpoint;
    private int highestCheckpointOrder = int.MinValue;
    private bool waitingForRespawn = false;

    public Vector3 CurrentRespawnPosition => _currentRespawnPosition;
    public Quaternion CurrentRespawnRotation => _currentRespawnRotation;
    public CheckpointZone ActiveCheckpoint => _activeCheckpoint;
    public int HighestCheckpointOrder => highestCheckpointOrder;
    public bool IsWaitingForRespawn => waitingForRespawn;

    private void Awake()
    {
        _characterController = GetComponent<CharacterController>();
        _parkourController = GetComponent<ThirdPersonParkourController>();
        _ragdollController = GetComponent<PlayerRagdollController>();

        RecordInitialSpawnPose();
        _currentRespawnPosition = _initialSpawnPosition;
        _currentRespawnRotation = _initialSpawnRotation;
    }

    private void Update()
    {
        if (waitingForRespawn && IsKillZoneRespawnKeyPressed())
        {
            Respawn();
        }
    }

    private static bool IsKillZoneRespawnKeyPressed()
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

        if (_activeCheckpoint != null && _activeCheckpoint != zone)
        {
            _activeCheckpoint.SetActiveVisual(false);
        }

        highestCheckpointOrder = zone.CheckpointOrder;
        _activeCheckpoint = zone;
        _currentRespawnPosition = spawnPos;
        _currentRespawnRotation = spawnRot;

        zone.SetActiveVisual(true);
        return true;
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

        _activeCheckpoint = null;
        _currentRespawnPosition = checkpointSpawn.position;
        _currentRespawnRotation = checkpointSpawn.rotation;
        return true;
    }

    /// <summary>
    /// Safely teleports the player back to the current respawn position and rotation.
    /// </summary>
    [ContextMenu("Respawn Now")]
    public void Respawn()
    {
        waitingForRespawn = false;

        if (_ragdollController != null)
        {
            if (_ragdollController.IsRagdollActive)
            {
                _ragdollController.TeleportToSpawn();
            }
            else
            {
                _ragdollController.CancelGetUpAnimation();
            }
        }

        bool wasCcEnabled = _characterController != null && _characterController.enabled;
        if (wasCcEnabled)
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

        if (wasCcEnabled)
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

        if (_activeCheckpoint != null)
        {
            _activeCheckpoint.SetActiveVisual(false);
            _activeCheckpoint = null;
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
