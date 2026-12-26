using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Fall / out-of-bounds trigger zone that notifies PlayerRespawnHandler to wait for R-key respawn.
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public class KillZone : MonoBehaviour
{
    [Header("Trigger Settings")]
    [Tooltip("Brief cooldown (s) to prevent multiple colliders on the same player from triggering repeatedly.")]
    [Min(0f)]
    [SerializeField] private float respawnCooldown = 0.25f;

    [Header("Events")]
    public UnityEvent onPlayerKilled;

    private BoxCollider _boxCollider;
    private float _lastTriggerTime = float.NegativeInfinity;

    private void Reset()
    {
        EnsureTriggerCollider();
    }

    private void OnValidate()
    {
        EnsureTriggerCollider();
    }

    private void Awake()
    {
        EnsureTriggerCollider();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (Time.time - _lastTriggerTime < respawnCooldown)
        {
            return;
        }

        PlayerRespawnHandler respawnHandler = other.GetComponentInParent<PlayerRespawnHandler>();
        if (respawnHandler == null || respawnHandler.IsWaitingForRespawn)
        {
            return;
        }

        _lastTriggerTime = Time.time;

        respawnHandler.NotifyEnteredKillZone();
        onPlayerKilled?.Invoke();
    }

    private void EnsureTriggerCollider()
    {
        if (_boxCollider == null)
        {
            _boxCollider = GetComponent<BoxCollider>();
        }

        if (_boxCollider != null && !_boxCollider.isTrigger)
        {
            _boxCollider.isTrigger = true;
        }
    }

    private void OnDrawGizmos()
    {
        BoxCollider box = GetComponent<BoxCollider>();
        if (box == null)
        {
            return;
        }

        Matrix4x4 prevMatrix = Gizmos.matrix;
        Gizmos.matrix = transform.localToWorldMatrix;

        Gizmos.color = new Color(1f, 0.15f, 0.15f, 0.28f);
        Gizmos.DrawCube(box.center, box.size);

        Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.9f);
        Gizmos.DrawWireCube(box.center, box.size);

        Gizmos.matrix = prevMatrix;
    }
}
