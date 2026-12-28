using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using ParkourTraps.Player;

namespace ParkourTraps.Traps
{
    public enum TrapHitMode
    {
        Knockback,
        DamageOrRespawn,
        Both
    }

    /// <summary>
    /// Shared base class for all modular parkour traps.
    /// Handles CompareTag("Player") detection, per-target trigger cooldown, knockback / respawn dispatch,
    /// UnityEvent hooks, and Debug.Log diagnostics.
    /// </summary>
    public abstract class TrapBase : MonoBehaviour
    {
        [Header("Trap Response")]
        [Tooltip("Default is Knockback. Can switch to DamageOrRespawn or Both.")]
        [SerializeField] protected TrapHitMode hitMode = TrapHitMode.Knockback;

        [Tooltip("Horizontal launch speed applied to PlayerKnockbackReceiver.")]
        [SerializeField] protected float horizontalKnockbackForce = 11.0f;

        [Tooltip("Upward lift speed applied to PlayerKnockbackReceiver.")]
        [SerializeField] protected float upwardKnockbackForce = 6.0f;

        [Tooltip("Cooldown (seconds) per player to avoid repeated grazing triggers.")]
        [SerializeField] protected float triggerCooldown = 0.6f;

        [Header("Post-Knockback Ragdoll")]
        [Tooltip("If true (default for general traps), transitions into Ragdoll shortly after knockback launch.")]
        [SerializeField] protected bool enableRagdollAfterKnockback = true;

        [Tooltip("Delay (seconds) after knockback launch before turning into ragdoll so the launch is clearly visible.")]
        [Min(0f)]
        [SerializeField] protected float ragdollDelayAfterKnockback = 0.20f;

        [Tooltip("Fraction of current knockback velocity inherited by ragdoll rigidbodies (clamped against joint explosion).")]
        [Range(0.1f, 1.0f)]
        [SerializeField] protected float ragdollInheritVelocityScale = 0.65f;

        [Header("Debug & Events")]
        [SerializeField] protected bool enableDebugLog = true;
        public UnityEvent<GameObject> onPlayerTriggered;
        public UnityEvent<GameObject> onDamageOrRespawn;

        private readonly Dictionary<GameObject, float> _lastTriggerTimes = new Dictionary<GameObject, float>();

        public float HorizontalKnockbackForce { get => horizontalKnockbackForce; set => horizontalKnockbackForce = value; }
        public float UpwardKnockbackForce { get => upwardKnockbackForce; set => upwardKnockbackForce = value; }
        public TrapHitMode HitMode { get => hitMode; set => hitMode = value; }

        protected virtual void OnTriggerEnter(Collider other)
        {
            TryHandlePlayerCollider(other);
        }

        protected virtual void OnTriggerStay(Collider other)
        {
            TryHandlePlayerCollider(other);
        }

        protected bool TryHandlePlayerCollider(Collider other)
        {
            if (!IsTrapHazardActive())
                return false;

            GameObject playerObj = ResolvePlayerRoot(other);
            if (playerObj == null)
                return false;

            float now = Time.time;
            if (_lastTriggerTimes.TryGetValue(playerObj, out float lastTime) && (now - lastTime) < triggerCooldown)
            {
                return false;
            }

            _lastTriggerTimes[playerObj] = now;
            OnPlayerHit(playerObj, other);
            return true;
        }

        /// <summary>Override in traps with active/inactive windows (e.g., LaserBarrier, Timed FloorSpike).</summary>
        protected virtual bool IsTrapHazardActive() => true;

        /// <summary>Override in specialized traps (e.g., LaserBarrier -> Ragdoll, Landmine -> Delayed/Radius Explosion).</summary>
        protected virtual void OnPlayerHit(GameObject playerObj, Collider hitCollider)
        {
            Vector3 knockDir = ComputeKnockbackDirection(playerObj, hitCollider);
            ApplyStandardHitResponse(playerObj, knockDir, horizontalKnockbackForce, upwardKnockbackForce);
        }

        protected virtual Vector3 ComputeKnockbackDirection(GameObject playerObj, Collider hitCollider)
        {
            Vector3 dir = playerObj.transform.position - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f)
            {
                dir = -playerObj.transform.forward;
                dir.y = 0f;
            }
            return dir.normalized;
        }

        protected void ApplyStandardHitResponse(GameObject playerObj, Vector3 direction, float horizForce, float upForce)
        {
            // 無敵模式（God Mode）：完全免疫所有陷阱的擊飛、扣血、重生與布娃娃觸發
            if (PlayerRagdollController.IsGlobalGodModeActive)
            {
                return;
            }

            PlayerRagdollController ragdoll = playerObj.GetComponentInParent<PlayerRagdollController>();

            // Ragdoll immunity rule: completely ignore knockback & duplicate ragdoll while ragdolled or in post-recovery immunity
            if (hitMode == TrapHitMode.Knockback && ragdoll != null && (ragdoll.IsKnockbackImmune || ragdoll.HasPendingRagdoll))
            {
                return;
            }

            if (enableDebugLog)
            {
                Debug.Log($"[{GetType().Name}] '{name}' hit player '{playerObj.name}' (mode={hitMode}, horiz={horizForce:F1}, up={upForce:F1}, ragdollAfter={enableRagdollAfterKnockback}).", this);
            }

            onPlayerTriggered?.Invoke(playerObj);

            if (hitMode == TrapHitMode.Knockback || hitMode == TrapHitMode.Both)
            {
                PlayerKnockbackReceiver receiver = playerObj.GetComponentInParent<PlayerKnockbackReceiver>();
                if (receiver != null)
                {
                    receiver.ApplyKnockback(direction, horizForce, upForce);
                }
                else
                {
                    Debug.LogWarning($"[{GetType().Name}] Player '{playerObj.name}' is missing PlayerKnockbackReceiver!", this);
                }

                if (enableRagdollAfterKnockback && ragdoll != null)
                {
                    ragdoll.ScheduleRagdollAfterKnockback(ragdollDelayAfterKnockback, ragdollInheritVelocityScale, direction);
                }
            }

            if (hitMode == TrapHitMode.DamageOrRespawn || hitMode == TrapHitMode.Both)
            {
                onDamageOrRespawn?.Invoke(playerObj);

                // If purely DamageOrRespawn and no external listener handles respawn, gracefully respawn via PlayerRagdollController.
                if (hitMode == TrapHitMode.DamageOrRespawn &&
                    (onDamageOrRespawn == null || onDamageOrRespawn.GetPersistentEventCount() == 0))
                {
                    if (ragdoll != null)
                    {
                        ragdoll.TeleportToSpawn();
                    }
                }
            }
        }

        protected static GameObject ResolvePlayerRoot(Collider other)
        {
            if (other == null) return null;
            if (other.CompareTag("Player")) return other.gameObject;

            Transform cur = other.transform.parent;
            while (cur != null)
            {
                if (cur.CompareTag("Player"))
                    return cur.gameObject;
                cur = cur.parent;
            }
            return null;
        }
    }
}
