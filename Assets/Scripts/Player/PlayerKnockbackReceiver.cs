using UnityEngine;
using UnityEngine.Events;

namespace ParkourTraps.Player
{
    /// <summary>
    /// Handles external knockback impulses for both CharacterController and Rigidbody players.
    /// Maintains an independent knockback velocity with damping decay and temporarily suppresses
    /// ground snapping so the character genuinely launches into the air instead of sliding in place.
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerKnockbackReceiver : MonoBehaviour
    {
        [Header("Knockback Physics")]
        [Tooltip("Gravity applied to the vertical knockback velocity when driving a CharacterController.")]
        [SerializeField] private float gravity = 22f;

        [Tooltip("Horizontal drag while airborne (moderate damping for controlled short launch).")]
        [SerializeField] private float airHorizontalDrag = 1.8f;

        [Tooltip("Horizontal drag once landed back on the ground.")]
        [SerializeField] private float groundHorizontalDrag = 8.0f;

        [Tooltip("Seconds to suppress ground-snap after a knockback impulse so the player lifts off the floor.")]
        [SerializeField] private float groundSnapSuppressDuration = 0.25f;

        [Tooltip("Minimum speed below which knockback velocity snaps to zero.")]
        [SerializeField] private float stopThreshold = 0.15f;

        [Tooltip("Maximum allowed horizontal knockback speed to prevent tunneling.")]
        [SerializeField] private float maxHorizontalSpeed = 32f;

        [Tooltip("Maximum allowed upward knockback speed.")]
        [SerializeField] private float maxUpwardSpeed = 18f;

        [Header("Debug & Events")]
        [SerializeField] private bool enableDebugLog = true;
        public UnityEvent<Vector3> onKnockbackApplied;

        private CharacterController _characterController;
        private Rigidbody _rigidbody;
        private PlayerRagdollController _ragdollController;
        private Vector3 _knockbackVelocity;
        private float _groundSnapSuppressTimer;
        private int _lastConsumedFrame = -1;

        /// <summary>Current external knockback velocity (world space).</summary>
        public Vector3 KnockbackVelocity => _knockbackVelocity;

        /// <summary>True while knockback velocity is still active.</summary>
        public bool IsKnockedBack => _knockbackVelocity.sqrMagnitude > stopThreshold * stopThreshold;

        /// <summary>True while ground-snapping should be disabled so the character can leave the floor.</summary>
        public bool SuppressGroundSnap => _groundSnapSuppressTimer > 0f || _knockbackVelocity.y > 0.1f;

        private void Awake()
        {
            _characterController = GetComponent<CharacterController>();
            _rigidbody = GetComponent<Rigidbody>();
            _ragdollController = GetComponent<PlayerRagdollController>();
        }

        /// <summary>
        /// Applies a directional knockback impulse to the player.
        /// Silently ignored while in Ragdoll mode or during post-ragdoll recovery immunity.
        /// </summary>
        /// <param name="direction">World-space direction away from the hazard (horizontal component used).</param>
        /// <param name="horizontalForce">Horizontal launch speed / impulse magnitude.</param>
        /// <param name="upwardForce">Upward launch speed / impulse magnitude.</param>
        public void ApplyKnockback(Vector3 direction, float horizontalForce, float upwardForce)
        {
            // 無敵模式（God Mode）入口直接攔截：完全免疫所有陷阱擊飛
            if (PlayerRagdollController.IsGlobalGodModeActive)
            {
                return;
            }

            // Ragdoll immunity rule: never knock back or log-spam while ragdolled or in post-recovery protection
            if (_ragdollController == null)
            {
                _ragdollController = GetComponent<PlayerRagdollController>();
            }
            if (_ragdollController != null && _ragdollController.IsKnockbackImmune)
            {
                return;
            }

            Vector3 flatDir = new Vector3(direction.x, 0f, direction.z);
            if (flatDir.sqrMagnitude < 0.0001f)
            {
                flatDir = -transform.forward;
                flatDir.y = 0f;
            }
            flatDir.Normalize();

            float clampedHoriz = Mathf.Clamp(horizontalForce, 0f, maxHorizontalSpeed);
            float clampedUp = Mathf.Clamp(upwardForce, 0f, maxUpwardSpeed);
            Vector3 impulse = flatDir * clampedHoriz + Vector3.up * clampedUp;

            if (_characterController != null && _characterController.enabled)
            {
                _knockbackVelocity = impulse;
                _groundSnapSuppressTimer = groundSnapSuppressDuration;
            }
            else if (_rigidbody != null && !_rigidbody.isKinematic)
            {
                _rigidbody.AddForce(impulse, ForceMode.VelocityChange);
            }
            else
            {
                // Fallback for custom controllers without CC or dynamic RB
                _knockbackVelocity = impulse;
                _groundSnapSuppressTimer = groundSnapSuppressDuration;
            }

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerKnockbackReceiver] Knockback applied to '{name}': dir={flatDir}, horiz={clampedHoriz:F1}, up={clampedUp:F1}", this);
            }

            onKnockbackApplied?.Invoke(impulse);
        }

        /// <summary>
        /// Convenience overload for radial explosions such as landmines.
        /// </summary>
        public void ApplyExplosionKnockback(Vector3 explosionCenter, float horizontalForce, float upwardForce)
        {
            Vector3 dir = transform.position - explosionCenter;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f)
            {
                dir = -transform.forward;
            }
            ApplyKnockback(dir.normalized, horizontalForce, upwardForce);
        }

        /// <summary>
        /// Clears any active knockback velocity immediately (called when entering ragdoll or respawning).
        /// </summary>
        public void ClearKnockback()
        {
            _knockbackVelocity = Vector3.zero;
            _groundSnapSuppressTimer = 0f;
        }

        /// <summary>Alias for ClearKnockback().</summary>
        public void ResetKnockback() => ClearKnockback();

        /// <summary>
        /// Called by a CharacterController movement script each frame to integrate and decay
        /// the external knockback velocity into a single unified CharacterController.Move call.
        /// </summary>
        public Vector3 ConsumeKnockbackVelocity(float deltaTime, bool isGrounded)
        {
            _lastConsumedFrame = Time.frameCount;
            StepKnockback(deltaTime, isGrounded);
            return _knockbackVelocity;
        }

        private void LateUpdate()
        {
            // Standalone fallback: if no movement script called ConsumeKnockbackVelocity this frame,
            // move the CharacterController directly so knockback always works out of the box.
            if (_lastConsumedFrame == Time.frameCount)
                return;

            if (_characterController == null || !_characterController.enabled)
                return;

            if (!IsKnockedBack && _groundSnapSuppressTimer <= 0f)
                return;

            float dt = Time.deltaTime;
            bool grounded = _characterController.isGrounded && !SuppressGroundSnap;
            StepKnockback(dt, grounded);
            _characterController.Move(_knockbackVelocity * dt);
        }

        private void StepKnockback(float dt, bool isGrounded)
        {
            if (_groundSnapSuppressTimer > 0f)
            {
                _groundSnapSuppressTimer = Mathf.Max(0f, _groundSnapSuppressTimer - dt);
            }

            if (!IsKnockedBack)
            {
                _knockbackVelocity = Vector3.zero;
                return;
            }

            bool effectivelyGrounded = isGrounded && _groundSnapSuppressTimer <= 0f;

            // Horizontal damping
            Vector3 horiz = new Vector3(_knockbackVelocity.x, 0f, _knockbackVelocity.z);
            float drag = effectivelyGrounded ? groundHorizontalDrag : airHorizontalDrag;
            horiz = Vector3.Lerp(horiz, Vector3.zero, 1f - Mathf.Exp(-drag * dt));
            if (horiz.magnitude < stopThreshold)
            {
                horiz = Vector3.zero;
            }

            // Vertical gravity & landing reset
            float vy = _knockbackVelocity.y;
            if (effectivelyGrounded && vy <= 0f)
            {
                vy = 0f;
            }
            else
            {
                vy -= gravity * dt;
            }

            _knockbackVelocity = new Vector3(horiz.x, vy, horiz.z);

            if (effectivelyGrounded && horiz.sqrMagnitude < stopThreshold * stopThreshold && vy <= 0f)
            {
                _knockbackVelocity = Vector3.zero;
            }
        }
    }
}
