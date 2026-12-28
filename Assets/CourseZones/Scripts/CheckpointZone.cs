using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Checkpoint trigger zone (attach to the yellow CheckpointRing root).
/// Updates the ring glow color via MaterialPropertyBlock when activated.
/// </summary>
[RequireComponent(typeof(Collider))]
public class CheckpointZone : MonoBehaviour
{
    private static readonly int RingColorId = Shader.PropertyToID("_RingColor");

    [Header("Checkpoint Progress")]
    [Tooltip("Progression order of this checkpoint. Only checkpoints with a higher order than current progress can activate.")]
    [SerializeField] private int checkpointOrder = 1;

    [Header("Spawn Point")]
    [Tooltip("Optional custom respawn transform. If empty, defaults to 0.2m above this checkpoint ring.")]
    [SerializeField] private Transform spawnPoint;

    [Tooltip("Vertical offset (m) used when spawnPoint is not assigned.")]
    [SerializeField] private float fallbackSpawnHeightOffset = 0.2f;

    [Header("Glow Ring Visuals")]
    [Tooltip("Renderer using GlowRing.shader. Auto-detected in children if left empty.")]
    [SerializeField] private Renderer ringRenderer;

    [Tooltip("HDR golden-yellow color before the checkpoint is activated.")]
    [ColorUsage(true, true)]
    [SerializeField] private Color inactiveRingColor = new Color(2.2f, 1.7f, 0.15f, 1f);

    [Tooltip("HDR bright green color after the checkpoint is activated.")]
    [ColorUsage(true, true)]
    [SerializeField] private Color activatedRingColor = new Color(0.25f, 2.4f, 0.55f, 1f);

    [Header("Optional VFX & Audio")]
    [SerializeField] private ParticleSystem idleVfx;
    [SerializeField] private ParticleSystem activateBurstVfx;
    [SerializeField] private Light zoneLight;
    [SerializeField] private AudioSource activateAudio;

    [Header("Events")]
    public UnityEvent onActivated;

    private Collider _triggerCollider;
    private MaterialPropertyBlock _propertyBlock;
    private Material _runtimeRingMaterial;

    public int CheckpointOrder => checkpointOrder;
    public bool IsActivated { get; private set; }

    private void Reset()
    {
        EnsureTriggerCollider();
        if (ringRenderer == null)
        {
            ringRenderer = GetComponentInChildren<Renderer>();
        }
    }

    private void OnValidate()
    {
        EnsureTriggerCollider();
        if (ringRenderer == null)
        {
            ringRenderer = GetComponentInChildren<Renderer>();
        }
        SetActiveVisual(IsActivated);
    }

    private void Awake()
    {
        EnsureTriggerCollider();
        if (ringRenderer == null)
        {
            ringRenderer = GetComponentInChildren<Renderer>();
        }
        SetActiveVisual(false);
    }

    private void OnDestroy()
    {
        if (_runtimeRingMaterial != null)
        {
            Destroy(_runtimeRingMaterial);
            _runtimeRingMaterial = null;
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        PlayerRespawnHandler respawnHandler = other.GetComponentInParent<PlayerRespawnHandler>();
        if (respawnHandler == null && other.CompareTag("Player"))
        {
            respawnHandler = other.transform.root.GetComponentInChildren<PlayerRespawnHandler>();
        }

        if (respawnHandler == null)
        {
            return;
        }

        if (!respawnHandler.CompareTag("Player") && !other.CompareTag("Player"))
        {
            Debug.LogWarning($"[CheckpointZone] '{name}' 偵測到 '{respawnHandler.name}' 但其 Tag 為 '{respawnHandler.tag}'（建議設為 'Player'）。", this);
        }

        GetSpawnPose(out Vector3 targetPos, out Quaternion targetRot);
        if (!respawnHandler.TryActivateCheckpoint(this, targetPos, targetRot))
        {
            Debug.Log($"[CheckpointZone] 經過存檔點 '{name}' (Order={checkpointOrder})，維持現有較高進度 (HighestOrder={respawnHandler.HighestCheckpointOrder})。", this);
            return;
        }

        Debug.Log($"[CheckpointZone] 觸發存檔點 '{name}' (Order={checkpointOrder})！玩家='{respawnHandler.name}' (Tag='{respawnHandler.tag}')，重生座標={targetPos}", this);

        if (activateBurstVfx != null)
        {
            activateBurstVfx.Play();
        }

        if (activateAudio != null)
        {
            activateAudio.Play();
        }

        onActivated?.Invoke();
    }

    /// <summary>
    /// Resets this checkpoint back to its inactive visual and trigger state.
    /// </summary>
    [ContextMenu("Reset Checkpoint")]
    public void ResetCheckpoint()
    {
        IsActivated = false;
        SetActiveVisual(false);
    }

    public void GetSpawnPose(out Vector3 position, out Quaternion rotation)
    {
        if (spawnPoint != null)
        {
            position = spawnPoint.position;
            rotation = spawnPoint.rotation;
        }
        else
        {
            position = transform.position + Vector3.up * fallbackSpawnHeightOffset;
            rotation = transform.rotation;
        }
    }

    private void EnsureTriggerCollider()
    {
        if (_triggerCollider == null)
        {
            _triggerCollider = GetComponent<Collider>();
        }

        if (_triggerCollider != null && !_triggerCollider.isTrigger)
        {
            _triggerCollider.isTrigger = true;
        }
    }

    public void SetActiveVisual(bool active)
    {
        IsActivated = active;
        Color targetColor = active ? activatedRingColor : inactiveRingColor;

        if (ringRenderer != null)
        {
            if (Application.isPlaying)
            {
                // Clear any edit-mode MaterialPropertyBlock so it cannot override the runtime material color in URP.
                ringRenderer.SetPropertyBlock(null);
                if (_runtimeRingMaterial == null)
                {
                    _runtimeRingMaterial = ringRenderer.material;
                }
                _runtimeRingMaterial.SetColor(RingColorId, targetColor);
            }
            else
            {
                if (_propertyBlock == null)
                {
                    _propertyBlock = new MaterialPropertyBlock();
                }

                ringRenderer.GetPropertyBlock(_propertyBlock);
                _propertyBlock.SetColor(RingColorId, targetColor);
                ringRenderer.SetPropertyBlock(_propertyBlock);
            }
        }

        if (zoneLight != null)
        {
            Color clamped = new Color(
                Mathf.Clamp01(targetColor.r),
                Mathf.Clamp01(targetColor.g),
                Mathf.Clamp01(targetColor.b),
                1f);
            zoneLight.color = clamped;
        }

        if (Application.isPlaying)
        {
            UpdateIdleVfxState(active);
        }
    }

    private void UpdateIdleVfxState(bool active)
    {
        if (idleVfx == null)
        {
            return;
        }

        if (active)
        {
            idleVfx.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (idleVfx.gameObject != gameObject)
            {
                idleVfx.gameObject.SetActive(false);
            }
        }
        else
        {
            if (idleVfx.gameObject != gameObject && !idleVfx.gameObject.activeSelf)
            {
                idleVfx.gameObject.SetActive(true);
            }
            idleVfx.Play(true);
        }
    }

    private void OnDrawGizmos()
    {
        Collider col = GetComponent<Collider>();
        Color fillColor = IsActivated
            ? new Color(0.2f, 1f, 0.45f, 0.22f)
            : new Color(1f, 0.85f, 0.1f, 0.22f);
        Color wireColor = IsActivated
            ? new Color(0.2f, 1f, 0.45f, 0.9f)
            : new Color(1f, 0.85f, 0.1f, 0.9f);

        DrawColliderGizmo(col, fillColor, wireColor);

        GetSpawnPose(out Vector3 spawnPos, out Quaternion spawnRot);
        Vector3 forward = spawnRot * Vector3.forward;

        Gizmos.color = wireColor;
        Gizmos.DrawSphere(spawnPos, 0.12f);
        Gizmos.DrawRay(spawnPos, forward * 0.9f);

        Vector3 arrowTip = spawnPos + forward * 0.9f;
        Vector3 right = spawnRot * Vector3.right;
        Gizmos.DrawLine(arrowTip, arrowTip - forward * 0.22f + right * 0.15f);
        Gizmos.DrawLine(arrowTip, arrowTip - forward * 0.22f - right * 0.15f);
    }

    private void DrawColliderGizmo(Collider col, Color fillColor, Color wireColor)
    {
        if (col == null)
        {
            return;
        }

        Matrix4x4 prevMatrix = Gizmos.matrix;

        if (col is BoxCollider box)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = fillColor;
            Gizmos.DrawCube(box.center, box.size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(box.center, box.size);
        }
        else if (col is SphereCollider sphere)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = fillColor;
            Gizmos.DrawSphere(sphere.center, sphere.radius);
            Gizmos.color = wireColor;
            Gizmos.DrawWireSphere(sphere.center, sphere.radius);
        }
        else if (col is CapsuleCollider capsule)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Vector3 size = new Vector3(capsule.radius * 2f, capsule.height, capsule.radius * 2f);
            Gizmos.color = fillColor;
            Gizmos.DrawCube(capsule.center, size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(capsule.center, size);
        }
        else
        {
            Bounds b = col.bounds;
            Gizmos.color = fillColor;
            Gizmos.DrawCube(b.center, b.size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(b.center, b.size);
        }

        Gizmos.matrix = prevMatrix;
    }
}
