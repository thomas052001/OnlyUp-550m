using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using ParkourTraps.Traps;

namespace ParkourTraps.Player
{
    /// <summary>
    /// Controls toggling between normal animated CharacterController movement and full Humanoid Ragdoll physics.
    /// Compatible with the New Input System (press R to manually recover/respawn).
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerRagdollController : MonoBehaviour
    {
        public enum RecoveryMode
        {
            TeleportToSpawnPoint,
            StandUpInPlace
        }

        [Header("Core References")]
        [SerializeField] private Animator targetAnimator;
        [SerializeField] private CharacterController characterController;
        [SerializeField] private Transform hipsBone;
        [SerializeField] private Transform chestBone;
        [SerializeField] private Transform visualRoot;

        [Tooltip("Movement / input scripts disabled while in ragdoll mode.")]
        [SerializeField] private MonoBehaviour[] scriptsToDisable;

        [Header("Ragdoll Parts (Auto-populated by Editor Setup or Awake)")]
        [SerializeField] private Rigidbody[] ragdollRigidbodies;
        [SerializeField] private Collider[] ragdollColliders;

        [Header("Impulse Tuning (Anti-Explosion Clamps)")]
        [Tooltip("Maximum impulse magnitude applied when entering ragdoll directly (e.g., Laser) so strong knockback is preserved without joint explosion.")]
        [SerializeField] private float maxRagdollPushForce = 20.0f;

        [Tooltip("Maximum speed cap when inheriting knockback velocity into ragdoll rigidbodies (allows strong landmine/log launches without joint explosion).")]
        [SerializeField] private float maxInheritedRagdollSpeed = 22.0f;

        [Tooltip("Upward lift fraction relative to push force when entering ragdoll.")]
        [SerializeField] private float upwardLiftFactor = 0.42f;

        [Tooltip("Mild random tumble torque applied to hips/chest so character collapses naturally.")]
        [SerializeField] private float randomTorqueStrength = 3.5f;

        [Tooltip("Max depenetration velocity clamped on every ragdoll Rigidbody.")]
        [SerializeField] private float maxDepenetrationVelocity = 4.5f;

        [Tooltip("Max angular velocity clamped on every ragdoll Rigidbody.")]
        [SerializeField] private float maxAngularVelocity = 12f;

        [Header("Recovery Settings")]
        [Tooltip("Seconds before automatically recovering from ragdoll (1.2~1.5s for punchy tumble punishment). Set <= 0 to disable auto recovery.")]
        [SerializeField] private float autoRecoverDelay = 1.35f;

        [Tooltip("Whether recovery teleports back to SpawnPoint or stands up where the hips landed.")]
        [SerializeField] private RecoveryMode recoveryMode = RecoveryMode.TeleportToSpawnPoint;

        [Tooltip("Optional spawn point used for recovery/respawn. If null, uses initial Start position.")]
        [SerializeField] private Transform spawnPoint;

        [Tooltip("Allow pressing R key to manually recover or respawn at any time.")]
        [SerializeField] private bool allowManualResetKey = true;

        [Tooltip("Brief knockback immunity window (seconds) right after standing up from ragdoll.")]
        [Min(0f)]
        [SerializeField] private float postRagdollKnockbackImmunity = 0.4f;

        [Header("Smooth Get-Up Animation & Bone Pose Blend")]
        [Tooltip("If true (and recoveryMode is StandUpInPlace), smoothly blends ragdoll bones into the Ragdoll Get Up animation.")]
        [SerializeField] private bool enableGetUpAnimation = true;

        [Tooltip("Playback speed multiplier for the Ragdoll Get Up animation (synced to Animator Float 'GetUpSpeed').")]
        [Min(0.1f)]
        [SerializeField] private float getUpAnimSpeed = 1.15f;

        [Tooltip("Duration (seconds) to Slerp bone rotations and Hips position from ragdoll pose into Animator's get-up pose.")]
        [Range(0.05f, 0.8f)]
        [SerializeField] private float ragdollPoseBlendDuration = 0.25f;

        [Tooltip("Normalized time (0.3 ~ 1.0) of the get-up clip at which movement/jump control unlocks.")]
        [Range(0.3f, 1.0f)]
        [SerializeField] private float getUpUnlockNormalizedTime = 0.85f;

        [Tooltip("Length (seconds) of the Ragdoll Get Up AnimationClip (currently shares Standing Up.fbx = 1.65s).")]
        [Min(0.1f)]
        [SerializeField] private float getUpClipLength = 1.65f;

        [Tooltip("Extra knockback/ragdoll immunity buffer (seconds) added after get-up completes.")]
        [Min(0f)]
        [SerializeField] private float postGetUpImmunityBuffer = 0.25f;

        [Header("Debug & Events")]
        [SerializeField] private bool enableDebugLog = true;
        public UnityEvent onEnterRagdoll;
        public UnityEvent onRecoverFromRagdoll;

        private struct BonePose
        {
            public Transform Bone;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
        }

        private struct RagdollBoneSnapshot
        {
            public Transform Bone;
            public Quaternion StartLocalRotation;
        }

        private readonly List<BonePose> _initialBonePoses = new List<BonePose>();
        private readonly List<RagdollBoneSnapshot> _ragdollPoseSnapshots = new List<RagdollBoneSnapshot>();
        private Vector3 _initialRootPosition;
        private Quaternion _initialRootRotation;
        private Vector3 _initialVisualLocalPos;
        private Quaternion _initialVisualLocalRot;
        private float _ragdollTimer;
        private float _postRecoveryImmunityTimer;
        private Coroutine _pendingRagdollRoutine;
        private PlayerKnockbackReceiver _knockbackReceiver;
        private ThirdPersonParkourController _parkourController;
        private PlayerRespawnHandler _respawnHandler;

        // Smooth ragdoll -> get-up pose blend state
        private bool _isBlendingRagdollPose;
        private float _poseBlendTimer;
        private float _getUpTimer;
        private Vector3 _ragdollHipsStartLocalPos;
        private Quaternion _ragdollHipsStartLocalRot;

        // Cached Animator parameter availability (zero missing-param warnings)
        private bool _animatorParamsCached;
        private int _ragdollGetUpTrigHash;
        private int _isRagdollGettingUpHash;
        private int _getUpSpeedHash;
        private int _speedHash;
        private int _isGroundedHash;
        private int _vertVelHash;
        private int _isWalkingHash;
        private int _isHardLandingHash;
        private int _jumpTrigHash;
        private int _hardLandTrigHash;
        private int _mantleTrigHash;
        private int _nextIdleTrigHash;
        private bool _hasRagdollGetUpTrig;
        private bool _hasIsRagdollGettingUp;
        private bool _hasGetUpSpeed;
        private bool _hasSpeed;
        private bool _hasIsGrounded;
        private bool _hasVertVel;
        private bool _hasIsWalking;
        private bool _hasIsHardLanding;
        private bool _hasJumpTrig;
        private bool _hasHardLandTrig;
        private bool _hasMantleTrig;
        private bool _hasNextIdleTrig;

        /// <summary>Global testing God Mode flag (toggled via G key in CheckpointDebugTeleporter). Blocks all trap knockback, ragdoll, and KillZone death.</summary>
        public static bool IsGlobalGodModeActive { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticGodMode()
        {
            IsGlobalGodModeActive = false;
        }

        /// <summary>True from EnterRagdoll until RecoverFromRagdoll completes.</summary>
        public bool IsRagdollActive { get; private set; }

        /// <summary>True while smoothly blending ragdoll bones and playing the Ragdoll Get Up animation.</summary>
        public bool IsGettingUp { get; private set; }

        /// <summary>True while in God Mode, ragdoll mode, standing up from ragdoll, or during the post-recovery immunity buffer.</summary>
        public bool IsKnockbackImmune => IsGlobalGodModeActive || IsRagdollActive || IsGettingUp || _postRecoveryImmunityTimer > 0f;

        /// <summary>True when a knockback-to-ragdoll delayed transition is already queued.</summary>
        public bool HasPendingRagdoll => _pendingRagdollRoutine != null;

        public float AutoRecoverDelay { get => autoRecoverDelay; set => autoRecoverDelay = value; }
        public float PostRagdollKnockbackImmunity { get => postRagdollKnockbackImmunity; set => postRagdollKnockbackImmunity = Mathf.Max(0f, value); }
        public Transform SpawnPoint { get => spawnPoint; set => spawnPoint = value; }

        private void Awake()
        {
            CacheReferencesIfMissing();
            CaptureInitialPoses();
            IgnoreRagdollSelfCollisions();
            SetRagdollPhysicsState(false);
        }

        private void Start()
        {
            _initialRootPosition = transform.position;
            _initialRootRotation = transform.rotation;
            CacheAnimatorParams();
            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasGetUpSpeed) targetAnimator.SetFloat(_getUpSpeedHash, Mathf.Max(0.1f, getUpAnimSpeed));
                if (_hasIsRagdollGettingUp) targetAnimator.SetBool(_isRagdollGettingUpHash, false);
                if (_hasRagdollGetUpTrig) targetAnimator.ResetTrigger(_ragdollGetUpTrigHash);
            }
        }

        private void Update()
        {
            if (_postRecoveryImmunityTimer > 0f)
            {
                _postRecoveryImmunityTimer = Mathf.Max(0f, _postRecoveryImmunityTimer - Time.deltaTime);
            }

            if (IsGettingUp)
            {
                _getUpTimer -= Time.deltaTime;
                if (targetAnimator != null && targetAnimator.enabled && targetAnimator.runtimeAnimatorController != null)
                {
                    if (_hasGetUpSpeed) targetAnimator.SetFloat(_getUpSpeedHash, Mathf.Max(0.1f, getUpAnimSpeed));
                    if (_hasIsRagdollGettingUp) targetAnimator.SetBool(_isRagdollGettingUpHash, true);
                }

                if (_getUpTimer <= 0f)
                {
                    FinishGetUpAnimation();
                }
            }

            if (allowManualResetKey && IsManualResetPressed())
            {
                // 若角色掛載 PlayerRespawnHandler，R 鍵重生統一交由 PlayerRespawnHandler 傳送到最新存檔點，避免被覆蓋回起點
                if (_respawnHandler != null)
                {
                    return;
                }

                if (IsRagdollActive)
                {
                    RecoverFromRagdoll();
                }
                else
                {
                    TeleportToSpawn();
                }
                return;
            }

            if (IsRagdollActive && autoRecoverDelay > 0f)
            {
                _ragdollTimer += Time.deltaTime;
                if (_ragdollTimer >= autoRecoverDelay)
                {
                    RecoverFromRagdoll();
                }
            }
        }

        private void LateUpdate()
        {
            if (!_isBlendingRagdollPose || IsRagdollActive)
                return;

            _poseBlendTimer += Time.deltaTime;
            float dur = Mathf.Max(0.01f, ragdollPoseBlendDuration);
            float t = Mathf.Clamp01(_poseBlendTimer / dur);
            float smoothT = Mathf.SmoothStep(0f, 1f, t);

            if (hipsBone != null)
            {
                hipsBone.localPosition = Vector3.Lerp(_ragdollHipsStartLocalPos, hipsBone.localPosition, smoothT);
                hipsBone.localRotation = Quaternion.Slerp(_ragdollHipsStartLocalRot, hipsBone.localRotation, smoothT);
            }

            for (int i = 0; i < _ragdollPoseSnapshots.Count; i++)
            {
                RagdollBoneSnapshot snap = _ragdollPoseSnapshots[i];
                if (snap.Bone != null)
                {
                    snap.Bone.localRotation = Quaternion.Slerp(snap.StartLocalRotation, snap.Bone.localRotation, smoothT);
                }
            }

            if (t >= 1f)
            {
                _isBlendingRagdollPose = false;
            }
        }

        /// <summary>
        /// Schedules transitioning into ragdoll shortly after a knockback launch so the player
        /// visibly launches off the ground first, then inherits clamped linearVelocity into ragdoll limbs.
        /// </summary>
        public void ScheduleRagdollAfterKnockback(float delaySeconds, float inheritVelocityScale, Vector3 fallbackDirection)
        {
            if (IsGlobalGodModeActive || IsKnockbackImmune || _pendingRagdollRoutine != null)
                return;

            if (delaySeconds <= 0.001f)
            {
                EnterRagdollInheritingKnockback(inheritVelocityScale, fallbackDirection);
                return;
            }

            _pendingRagdollRoutine = StartCoroutine(DelayedRagdollAfterKnockbackRoutine(delaySeconds, inheritVelocityScale, fallbackDirection));
        }

        private System.Collections.IEnumerator DelayedRagdollAfterKnockbackRoutine(float delaySeconds, float inheritVelocityScale, Vector3 fallbackDirection)
        {
            yield return new WaitForSeconds(delaySeconds);
            _pendingRagdollRoutine = null;

            if (IsKnockbackImmune)
                yield break;

            EnterRagdollInheritingKnockback(inheritVelocityScale, fallbackDirection);
        }

        private void EnterRagdollInheritingKnockback(float inheritVelocityScale, Vector3 fallbackDirection)
        {
            if (IsRagdollActive)
                return;

            Vector3 currentVel = Vector3.zero;
            if (_knockbackReceiver != null)
            {
                currentVel = _knockbackReceiver.KnockbackVelocity;
                // Clear residual knockback immediately so recovery never slides away on old velocity
                _knockbackReceiver.ClearKnockback();
            }

            if (currentVel.sqrMagnitude < 0.05f && fallbackDirection.sqrMagnitude > 0.001f)
            {
                Vector3 flat = new Vector3(fallbackDirection.x, 0f, fallbackDirection.z).normalized;
                currentVel = flat * 4.0f + Vector3.up * 1.5f;
            }

            float scale = Mathf.Clamp(inheritVelocityScale, 0.1f, 1.0f);
            Vector3 scaledVel = currentVel * scale;
            if (scaledVel.magnitude > maxInheritedRagdollSpeed)
            {
                scaledVel = scaledVel.normalized * maxInheritedRagdollSpeed;
            }

            ActivateRagdollCore();
            ApplyInheritedLinearVelocity(scaledVel);

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerRagdollController] '{name}' transitioned from Knockback -> RAGDOLL (inheritedVel={scaledVel.magnitude:F1} m/s, scale={scale:F2}).", this);
            }

            onEnterRagdoll?.Invoke();
        }

        /// <summary>
        /// Triggers ragdoll mode directly with a controlled push impulse and tumble torque (used by Laser).
        /// Ignores duplicate triggers if already in ragdoll mode.
        /// </summary>
        public void EnterRagdoll(Vector3 hitDirection, float pushForce)
        {
            if (IsGlobalGodModeActive || IsRagdollActive)
                return;

            CancelPendingRagdoll();

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ClearKnockback();
            }

            ActivateRagdollCore();
            ApplyRagdollImpulse(hitDirection, pushForce);

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerRagdollController] '{name}' entered RAGDOLL mode (pushForce={pushForce:F1}, recover in {autoRecoverDelay:F1}s or press R).", this);
            }

            onEnterRagdoll?.Invoke();
        }

        private void ActivateRagdollCore()
        {
            CancelGetUpAnimation();
            IsRagdollActive = true;
            _ragdollTimer = 0f;
            _postRecoveryImmunityTimer = 0f;

            if (targetAnimator != null)
            {
                targetAnimator.enabled = false;
            }

            if (characterController != null)
            {
                characterController.enabled = false;
            }

            if (scriptsToDisable != null)
            {
                for (int i = 0; i < scriptsToDisable.Length; i++)
                {
                    if (scriptsToDisable[i] != null && scriptsToDisable[i] != this)
                    {
                        scriptsToDisable[i].enabled = false;
                    }
                }
            }

            SetRagdollPhysicsState(true);
        }

        private void ApplyInheritedLinearVelocity(Vector3 hipsLinearVelocity)
        {
            Rigidbody hipsRb = hipsBone != null ? hipsBone.GetComponent<Rigidbody>() : null;
            Rigidbody chestRb = chestBone != null ? chestBone.GetComponent<Rigidbody>() : null;

            if (ragdollRigidbodies != null)
            {
                for (int i = 0; i < ragdollRigidbodies.Length; i++)
                {
                    Rigidbody rb = ragdollRigidbodies[i];
                    if (rb == null) continue;

                    Vector3 targetVel;
                    if (rb == hipsRb) targetVel = hipsLinearVelocity;
                    else if (rb == chestRb) targetVel = hipsLinearVelocity * 0.85f;
                    else targetVel = hipsLinearVelocity * 0.65f;

#if UNITY_6000_0_OR_NEWER
                    rb.linearVelocity = targetVel;
#else
                    rb.velocity = targetVel;
#endif
                }
            }

            if (hipsRb != null)
            {
                hipsRb.AddTorque(Random.insideUnitSphere * randomTorqueStrength, ForceMode.VelocityChange);
            }
            if (chestRb != null)
            {
                chestRb.AddTorque(Random.insideUnitSphere * (randomTorqueStrength * 0.65f), ForceMode.VelocityChange);
            }
        }

        private void CancelPendingRagdoll()
        {
            if (_pendingRagdollRoutine != null)
            {
                StopCoroutine(_pendingRagdollRoutine);
                _pendingRagdollRoutine = null;
            }
        }

        /// <summary>
        /// Applies a controlled velocity impulse and mild random torque to the core ragdoll bones.
        /// </summary>
        public void ApplyRagdollImpulse(Vector3 hitDirection, float pushForce)
        {
            if (!IsRagdollActive)
                return;

            Vector3 dir = new Vector3(hitDirection.x, 0f, hitDirection.z);
            if (dir.sqrMagnitude < 0.0001f)
            {
                dir = -transform.forward;
                dir.y = 0f;
            }
            dir.Normalize();

            float clampedForce = Mathf.Clamp(pushForce, 0f, maxRagdollPushForce);
            Vector3 velocityImpulse = (dir + Vector3.up * upwardLiftFactor).normalized * clampedForce;

            // Apply primary impulse to hips and chest so the whole body reacts cohesively without tearing joints.
            Rigidbody hipsRb = hipsBone != null ? hipsBone.GetComponent<Rigidbody>() : null;
            Rigidbody chestRb = chestBone != null ? chestBone.GetComponent<Rigidbody>() : null;

            if (ragdollRigidbodies != null)
            {
                for (int i = 0; i < ragdollRigidbodies.Length; i++)
                {
                    Rigidbody rb = ragdollRigidbodies[i];
                    if (rb == null) continue;
                    // Gentle base momentum on all limbs to prevent sudden joint stretch
                    rb.AddForce(velocityImpulse * 0.55f, ForceMode.VelocityChange);
                }
            }

            if (hipsRb != null)
            {
                hipsRb.AddForce(velocityImpulse * 0.45f, ForceMode.VelocityChange);
                hipsRb.AddTorque(Random.insideUnitSphere * randomTorqueStrength, ForceMode.VelocityChange);
            }

            if (chestRb != null)
            {
                chestRb.AddForce(velocityImpulse * 0.35f, ForceMode.VelocityChange);
                chestRb.AddTorque(Random.insideUnitSphere * (randomTorqueStrength * 0.7f), ForceMode.VelocityChange);
            }
        }

        /// <summary>
        /// Immediately cancels any active bone-snapshot pose blend and Ragdoll Get Up state.
        /// Called when teleporting/respawning or entering Goal/Victory celebration so the character never gets stuck.
        /// </summary>
        public void CancelGetUpAnimation()
        {
            _isBlendingRagdollPose = false;
            _poseBlendTimer = 0f;
            _getUpTimer = 0f;
            IsGettingUp = false;

            CacheAnimatorParams();
            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsRagdollGettingUp) targetAnimator.SetBool(_isRagdollGettingUpHash, false);
                if (_hasRagdollGetUpTrig) targetAnimator.ResetTrigger(_ragdollGetUpTrigHash);
            }
        }

        private void FinishGetUpAnimation()
        {
            _isBlendingRagdollPose = false;
            _poseBlendTimer = 0f;
            _getUpTimer = 0f;
            IsGettingUp = false;
            _postRecoveryImmunityTimer = Mathf.Max(_postRecoveryImmunityTimer, postGetUpImmunityBuffer);

            CacheAnimatorParams();
            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsRagdollGettingUp) targetAnimator.SetBool(_isRagdollGettingUpHash, false);
                if (_hasRagdollGetUpTrig) targetAnimator.ResetTrigger(_ragdollGetUpTrigHash);
            }
        }

        /// <summary>
        /// Exits ragdoll mode, clears all limb velocities, locks rigidbodies back to kinematic,
        /// and either blends smoothly into the Ragdoll Get Up animation in place or teleports to SpawnPoint.
        /// </summary>
        public void RecoverFromRagdoll()
        {
            if (!IsRagdollActive)
                return;

            Vector3 hipsWorldPos = hipsBone != null ? hipsBone.position : transform.position;
            Quaternion hipsWorldRot = hipsBone != null ? hipsBone.rotation : transform.rotation;

            // Smooth in-place get-up flow when enabled, StandUpInPlace is selected, and valid ground exists beneath Hips
            if (enableGetUpAnimation &&
                recoveryMode == RecoveryMode.StandUpInPlace &&
                hipsBone != null &&
                targetAnimator != null &&
                TryFindValidRecoveryGround(hipsWorldPos, out RaycastHit groundHit))
            {
                RecoverInPlaceWithGetUpBlend(hipsWorldPos, hipsWorldRot, groundHit);
                return;
            }

            // Fallback / TeleportToSpawnPoint recovery (preserves original behavior)
            CancelGetUpAnimation();

            // 1. Zero all velocities and lock limbs back to kinematic
            SetRagdollPhysicsState(false);

            // 2. Restore bone local poses cleanly
            RestoreInitialPoses();

            // 3. Reposition root safely (via ThirdPersonParkourController.TeleportTo when available)
            Vector3 targetPos;
            Quaternion targetRot;
            if (recoveryMode == RecoveryMode.TeleportToSpawnPoint)
            {
                GetSpawnPose(out targetPos, out targetRot);
            }
            else if (TryFindValidRecoveryGround(hipsWorldPos, out RaycastHit fallbackGround))
            {
                targetPos = ComputeGroundedRootPosition(hipsWorldPos, fallbackGround.point.y);
                targetRot = ComputeRecoveryRootRotation();
            }
            else
            {
                // Fell into void with no ground below -> safely return to SpawnPoint
                GetSpawnPose(out targetPos, out targetRot);
            }

            if (_parkourController != null)
            {
                _parkourController.TeleportTo(targetPos, targetRot);
            }
            else
            {
                transform.SetPositionAndRotation(targetPos, targetRot);
                if (_knockbackReceiver != null)
                {
                    _knockbackReceiver.ResetKnockback();
                }
            }

            // 4. Re-enable Animator, CharacterController, and movement scripts
            if (targetAnimator != null)
            {
                targetAnimator.enabled = true;
                targetAnimator.Rebind();
                targetAnimator.Update(0f);
            }

            if (characterController != null)
            {
                characterController.enabled = true;
            }

            if (scriptsToDisable != null)
            {
                for (int i = 0; i < scriptsToDisable.Length; i++)
                {
                    if (scriptsToDisable[i] != null && scriptsToDisable[i] != this)
                    {
                        scriptsToDisable[i].enabled = true;
                    }
                }
            }

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ClearKnockback();
            }

            IsRagdollActive = false;
            _ragdollTimer = 0f;
            _postRecoveryImmunityTimer = Mathf.Max(0f, postRagdollKnockbackImmunity);

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerRagdollController] '{name}' recovered from RAGDOLL mode ({recoveryMode}, knockback immunity {postRagdollKnockbackImmunity:F2}s).", this);
            }

            onRecoverFromRagdoll?.Invoke();
        }

        private void RecoverInPlaceWithGetUpBlend(Vector3 savedHipsWorldPos, Quaternion savedHipsWorldRot, RaycastHit groundHit)
        {
            // 1. Compute grounded root position (matching CharacterController skinWidth/center grounding) and horizontal facing yaw
            Vector3 targetRootPos = ComputeGroundedRootPosition(savedHipsWorldPos, groundHit.point.y);
            Quaternion targetRootRot = ComputeRecoveryRootRotation();

            // 2. Lock ragdoll physics off without wiping current bone rotations yet
            SetRagdollPhysicsState(false);

            // Restore visualRoot local offset (preserves grounded WalkingModel.localPosition.y)
            if (visualRoot != null)
            {
                visualRoot.localPosition = _initialVisualLocalPos;
                visualRoot.localRotation = _initialVisualLocalRot;
            }

            // Move & rotate root to aligned ground position, then re-anchor Hips to its exact fallen world pose so it never pops
            transform.SetPositionAndRotation(targetRootPos, targetRootRot);
            hipsBone.SetPositionAndRotation(savedHipsWorldPos, savedHipsWorldRot);
            Physics.SyncTransforms();

            // 3. Snapshot all skeleton bone localRotations & Hips localPosition BEFORE re-enabling Animator
            CaptureRagdollPoseSnapshot();

            // 4. Enter IsGettingUp BEFORE re-enabling movement scripts so ThirdPersonParkourController immediately locks controls
            float effectiveSpeed = Mathf.Max(0.1f, getUpAnimSpeed);
            float getUpDuration = (Mathf.Max(0.1f, getUpClipLength) / effectiveSpeed) * Mathf.Clamp(getUpUnlockNormalizedTime, 0.3f, 1.0f);

            IsRagdollActive = false;
            _ragdollTimer = 0f;
            IsGettingUp = true;
            _getUpTimer = getUpDuration;
            _isBlendingRagdollPose = true;
            _poseBlendTimer = 0f;
            _postRecoveryImmunityTimer = Mathf.Max(postRagdollKnockbackImmunity, getUpDuration + postGetUpImmunityBuffer);

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ResetKnockback();
            }

            // 5. Re-enable CharacterController, Animator, and movement scripts
            if (characterController != null)
            {
                characterController.enabled = true;
            }

            if (targetAnimator != null)
            {
                targetAnimator.enabled = true;
                CacheAnimatorParams();

                if (targetAnimator.runtimeAnimatorController != null)
                {
                    if (_hasJumpTrig) targetAnimator.ResetTrigger(_jumpTrigHash);
                    if (_hasHardLandTrig) targetAnimator.ResetTrigger(_hardLandTrigHash);
                    if (_hasMantleTrig) targetAnimator.ResetTrigger(_mantleTrigHash);
                    if (_hasNextIdleTrig) targetAnimator.ResetTrigger(_nextIdleTrigHash);

                    if (_hasSpeed) targetAnimator.SetFloat(_speedHash, 0f);
                    if (_hasIsGrounded) targetAnimator.SetBool(_isGroundedHash, true);
                    if (_hasVertVel) targetAnimator.SetFloat(_vertVelHash, 0f);
                    if (_hasIsWalking) targetAnimator.SetBool(_isWalkingHash, false);
                    if (_hasIsHardLanding) targetAnimator.SetBool(_isHardLandingHash, false);

                    if (_hasGetUpSpeed) targetAnimator.SetFloat(_getUpSpeedHash, effectiveSpeed);
                    if (_hasIsRagdollGettingUp) targetAnimator.SetBool(_isRagdollGettingUpHash, true);
                    if (_hasRagdollGetUpTrig) targetAnimator.SetTrigger(_ragdollGetUpTrigHash);
                }

                // Force Animator to evaluate the transition into Ragdoll Get Up immediately on this frame
                targetAnimator.Update(0f);
            }

            if (scriptsToDisable != null)
            {
                for (int i = 0; i < scriptsToDisable.Length; i++)
                {
                    if (scriptsToDisable[i] != null && scriptsToDisable[i] != this)
                    {
                        scriptsToDisable[i].enabled = true;
                    }
                }
            }

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerRagdollController] '{name}' smooth RAGDOLL -> GET UP (groundY={groundHit.point.y:F3}, rootY={targetRootPos.y:F3}, speed={effectiveSpeed:F2}x, blend={ragdollPoseBlendDuration:F2}s, unlock={getUpDuration:F2}s, immunity={_postRecoveryImmunityTimer:F2}s).", this);
            }

            onRecoverFromRagdoll?.Invoke();
        }

        private bool TryFindValidRecoveryGround(Vector3 hipsWorldPos, out RaycastHit bestHit)
        {
            bestHit = default;
            Vector3 origin = hipsWorldPos + Vector3.up * 1.0f;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 6.0f, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0)
                return false;

            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null || h.transform.IsChildOf(transform))
                    continue;
                if (h.distance >= bestDist)
                    continue;
                if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic)
                    continue;
                if (h.collider.GetComponentInParent<TrapBase>() != null ||
                    h.collider.GetComponentInParent<MovingTrap>() != null ||
                    h.collider.GetComponentInParent<RollingLogSpawner>() != null)
                    continue;
                if (h.normal.y < 0.5f)
                    continue;

                bestDist = h.distance;
                bestHit = h;
                found = true;
            }
            return found;
        }

        private Vector3 ComputeGroundedRootPosition(Vector3 hipsWorldPos, float groundY)
        {
            float restOffsetY = 0.025f;
            if (characterController != null)
            {
                restOffsetY = -(characterController.center.y - characterController.height * 0.5f - characterController.skinWidth) * transform.lossyScale.y;
            }
            return new Vector3(hipsWorldPos.x, groundY + restOffsetY, hipsWorldPos.z);
        }

        private Quaternion ComputeRecoveryRootRotation()
        {
            Vector3 flatDir = Vector3.zero;
            if (hipsBone != null)
            {
                // Determine whether pelvis front faces sky (lying on back) or floor (lying on stomach)
                bool isFaceUp = Vector3.Dot(hipsBone.forward, Vector3.up) > 0f;
                Vector3 rawDir = isFaceUp ? -hipsBone.up : hipsBone.up;
                flatDir = new Vector3(rawDir.x, 0f, rawDir.z);

                if (flatDir.sqrMagnitude < 0.01f)
                {
                    flatDir = new Vector3(hipsBone.forward.x, 0f, hipsBone.forward.z);
                }
            }

            if (flatDir.sqrMagnitude < 0.01f)
            {
                flatDir = new Vector3(transform.forward.x, 0f, transform.forward.z);
            }
            if (flatDir.sqrMagnitude < 0.01f)
            {
                flatDir = Vector3.forward;
            }

            return Quaternion.LookRotation(flatDir.normalized, Vector3.up);
        }

        private void CaptureRagdollPoseSnapshot()
        {
            _ragdollPoseSnapshots.Clear();
            if (hipsBone == null) return;

            _ragdollHipsStartLocalPos = hipsBone.localPosition;
            _ragdollHipsStartLocalRot = hipsBone.localRotation;

            Transform[] allBones = hipsBone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allBones.Length; i++)
            {
                Transform b = allBones[i];
                if (b == null || b == hipsBone) continue;
                _ragdollPoseSnapshots.Add(new RagdollBoneSnapshot
                {
                    Bone = b,
                    StartLocalRotation = b.localRotation
                });
            }
        }

        private void CacheAnimatorParams()
        {
            if (_animatorParamsCached || targetAnimator == null || targetAnimator.runtimeAnimatorController == null)
                return;

            _animatorParamsCached = true;
            _ragdollGetUpTrigHash = Animator.StringToHash("RagdollGetUp");
            _isRagdollGettingUpHash = Animator.StringToHash("IsRagdollGettingUp");
            _getUpSpeedHash = Animator.StringToHash("GetUpSpeed");
            _speedHash = Animator.StringToHash("Speed");
            _isGroundedHash = Animator.StringToHash("IsGrounded");
            _vertVelHash = Animator.StringToHash("VerticalVelocity");
            _isWalkingHash = Animator.StringToHash("IsWalking");
            _isHardLandingHash = Animator.StringToHash("IsHardLanding");
            _jumpTrigHash = Animator.StringToHash("Jump");
            _hardLandTrigHash = Animator.StringToHash("HardLand");
            _mantleTrigHash = Animator.StringToHash("Mantle");
            _nextIdleTrigHash = Animator.StringToHash("NextIdle");

            foreach (AnimatorControllerParameter p in targetAnimator.parameters)
            {
                if (p.nameHash == _ragdollGetUpTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasRagdollGetUpTrig = true;
                else if (p.nameHash == _isRagdollGettingUpHash && p.type == AnimatorControllerParameterType.Bool) _hasIsRagdollGettingUp = true;
                else if (p.nameHash == _getUpSpeedHash && p.type == AnimatorControllerParameterType.Float) _hasGetUpSpeed = true;
                else if (p.nameHash == _speedHash && p.type == AnimatorControllerParameterType.Float) _hasSpeed = true;
                else if (p.nameHash == _isGroundedHash && p.type == AnimatorControllerParameterType.Bool) _hasIsGrounded = true;
                else if (p.nameHash == _vertVelHash && p.type == AnimatorControllerParameterType.Float) _hasVertVel = true;
                else if (p.nameHash == _isWalkingHash && p.type == AnimatorControllerParameterType.Bool) _hasIsWalking = true;
                else if (p.nameHash == _isHardLandingHash && p.type == AnimatorControllerParameterType.Bool) _hasIsHardLanding = true;
                else if (p.nameHash == _jumpTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasJumpTrig = true;
                else if (p.nameHash == _hardLandTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasHardLandTrig = true;
                else if (p.nameHash == _mantleTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasMantleTrig = true;
                else if (p.nameHash == _nextIdleTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasNextIdleTrig = true;
            }
        }

        /// <summary>
        /// Cleanly exits ragdoll physics and restores Animator/movement scripts without moving the root,
        /// allowing PlayerRespawnHandler.Respawn() to teleport directly to the active checkpoint.
        /// </summary>
        public void ExitRagdollForRespawn()
        {
            CancelPendingRagdoll();
            CancelGetUpAnimation();

            if (!IsRagdollActive)
            {
                return;
            }

            SetRagdollPhysicsState(false);
            RestoreInitialPoses();

            if (targetAnimator != null)
            {
                targetAnimator.enabled = true;
                targetAnimator.Rebind();
                targetAnimator.Update(0f);
            }

            if (characterController != null)
            {
                characterController.enabled = true;
            }

            if (scriptsToDisable != null)
            {
                for (int i = 0; i < scriptsToDisable.Length; i++)
                {
                    if (scriptsToDisable[i] != null && scriptsToDisable[i] != this)
                    {
                        scriptsToDisable[i].enabled = true;
                    }
                }
            }

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ResetKnockback();
            }

            IsRagdollActive = false;
            _ragdollTimer = 0f;
            _postRecoveryImmunityTimer = Mathf.Max(0f, postRagdollKnockbackImmunity);
            onRecoverFromRagdoll?.Invoke();
        }

        /// <summary>
        /// Immediately teleports the player back to SpawnPoint (also recovers from ragdoll or cancels get-up if active).
        /// </summary>
        public void TeleportToSpawn()
        {
            CancelPendingRagdoll();
            CancelGetUpAnimation();

            if (IsRagdollActive)
            {
                RecoveryMode prev = recoveryMode;
                recoveryMode = RecoveryMode.TeleportToSpawnPoint;
                RecoverFromRagdoll();
                recoveryMode = prev;
                return;
            }

            if (_parkourController != null)
            {
                GetSpawnPose(out Vector3 pos, out Quaternion rot);
                _parkourController.TeleportTo(pos, rot);
            }
            else
            {
                if (_knockbackReceiver != null)
                {
                    _knockbackReceiver.ResetKnockback();
                }

                bool ccWasEnabled = characterController != null && characterController.enabled;
                if (ccWasEnabled) characterController.enabled = false;
                MoveRootToSpawn();
                if (ccWasEnabled) characterController.enabled = true;
            }

            if (enableDebugLog)
            {
                Debug.Log($"[PlayerRagdollController] '{name}' teleported to SpawnPoint.", this);
            }
        }

        /// <summary>
        /// Editor helper to assign pre-built ragdoll references during Prefab generation.
        /// </summary>
        public void AssignSetupReferences(
            Animator animator,
            CharacterController cc,
            Transform visual,
            Transform hips,
            Transform chest,
            Rigidbody[] rigidbodies,
            Collider[] colliders,
            MonoBehaviour[] disableOnRagdoll)
        {
            targetAnimator = animator;
            characterController = cc;
            visualRoot = visual;
            hipsBone = hips;
            chestBone = chest;
            ragdollRigidbodies = rigidbodies;
            ragdollColliders = colliders;
            scriptsToDisable = disableOnRagdoll;
        }

        private void GetSpawnPose(out Vector3 pos, out Quaternion rot)
        {
            if (_respawnHandler != null)
            {
                pos = _respawnHandler.CurrentRespawnPosition;
                rot = _respawnHandler.CurrentRespawnRotation;
            }
            else if (spawnPoint != null)
            {
                pos = spawnPoint.position;
                rot = spawnPoint.rotation;
            }
            else
            {
                pos = _initialRootPosition;
                rot = _initialRootRotation;
            }
        }

        private void MoveRootToSpawn()
        {
            GetSpawnPose(out Vector3 pos, out Quaternion rot);
            transform.SetPositionAndRotation(pos, rot);
        }

        private void SetRagdollPhysicsState(bool active)
        {
            if (ragdollRigidbodies != null)
            {
                for (int i = 0; i < ragdollRigidbodies.Length; i++)
                {
                    Rigidbody rb = ragdollRigidbodies[i];
                    if (rb == null) continue;

                    if (!active)
                    {
                        // Clear velocities before locking back to kinematic
                        if (!rb.isKinematic)
                        {
#if UNITY_6000_0_OR_NEWER
                            rb.linearVelocity = Vector3.zero;
#else
                            rb.velocity = Vector3.zero;
#endif
                            rb.angularVelocity = Vector3.zero;
                        }
                        rb.isKinematic = true;
                        rb.useGravity = false;
                        rb.detectCollisions = false;
                    }
                    else
                    {
                        rb.maxDepenetrationVelocity = maxDepenetrationVelocity;
                        rb.maxAngularVelocity = maxAngularVelocity;
                        rb.detectCollisions = true;
                        rb.isKinematic = false;
                        rb.useGravity = true;
#if UNITY_6000_0_OR_NEWER
                        rb.linearVelocity = Vector3.zero;
#else
                        rb.velocity = Vector3.zero;
#endif
                        rb.angularVelocity = Vector3.zero;
                    }
                }
            }

            if (ragdollColliders != null)
            {
                for (int i = 0; i < ragdollColliders.Length; i++)
                {
                    if (ragdollColliders[i] != null)
                    {
                        ragdollColliders[i].enabled = active;
                    }
                }
            }
        }

        private void IgnoreRagdollSelfCollisions()
        {
            if (ragdollColliders == null || ragdollColliders.Length < 2)
                return;

            for (int i = 0; i < ragdollColliders.Length; i++)
            {
                if (ragdollColliders[i] == null) continue;
                for (int j = i + 1; j < ragdollColliders.Length; j++)
                {
                    if (ragdollColliders[j] == null) continue;
                    Physics.IgnoreCollision(ragdollColliders[i], ragdollColliders[j], true);
                }

                if (characterController != null)
                {
                    Physics.IgnoreCollision(ragdollColliders[i], characterController, true);
                }
            }
        }

        private void CaptureInitialPoses()
        {
            _initialBonePoses.Clear();
            if (visualRoot != null)
            {
                _initialVisualLocalPos = visualRoot.localPosition;
                _initialVisualLocalRot = visualRoot.localRotation;
            }

            if (ragdollRigidbodies == null) return;
            for (int i = 0; i < ragdollRigidbodies.Length; i++)
            {
                if (ragdollRigidbodies[i] == null) continue;
                Transform t = ragdollRigidbodies[i].transform;
                _initialBonePoses.Add(new BonePose
                {
                    Bone = t,
                    LocalPosition = t.localPosition,
                    LocalRotation = t.localRotation
                });
            }
        }

        private void RestoreInitialPoses()
        {
            if (visualRoot != null)
            {
                visualRoot.localPosition = _initialVisualLocalPos;
                visualRoot.localRotation = _initialVisualLocalRot;
            }

            for (int i = 0; i < _initialBonePoses.Count; i++)
            {
                BonePose pose = _initialBonePoses[i];
                if (pose.Bone != null)
                {
                    pose.Bone.localPosition = pose.LocalPosition;
                    pose.Bone.localRotation = pose.LocalRotation;
                }
            }
        }

        private void CacheReferencesIfMissing()
        {
            _knockbackReceiver = GetComponent<PlayerKnockbackReceiver>();
            _parkourController = GetComponent<ThirdPersonParkourController>();
            _respawnHandler = GetComponent<PlayerRespawnHandler>();
            if (characterController == null) characterController = GetComponent<CharacterController>();
            if (targetAnimator == null) targetAnimator = GetComponentInChildren<Animator>();

            // Auto-wire movement script into scriptsToDisable if missing
            if (scriptsToDisable == null || scriptsToDisable.Length == 0)
            {
                List<MonoBehaviour> moveScripts = new List<MonoBehaviour>();
                if (_parkourController != null) moveScripts.Add(_parkourController);
                if (moveScripts.Count > 0) scriptsToDisable = moveScripts.ToArray();
            }

            if ((ragdollRigidbodies == null || ragdollRigidbodies.Length == 0) && targetAnimator != null)
            {
                Rigidbody[] allRbs = targetAnimator.GetComponentsInChildren<Rigidbody>(true);
                List<Rigidbody> list = new List<Rigidbody>();
                foreach (Rigidbody rb in allRbs)
                {
                    if (rb.gameObject != gameObject) list.Add(rb);
                }
                ragdollRigidbodies = list.ToArray();
            }

            if ((ragdollColliders == null || ragdollColliders.Length == 0) && ragdollRigidbodies != null)
            {
                List<Collider> cols = new List<Collider>();
                foreach (Rigidbody rb in ragdollRigidbodies)
                {
                    if (rb == null) continue;
                    Collider col = rb.GetComponent<Collider>();
                    if (col != null) cols.Add(col);
                }
                ragdollColliders = cols.ToArray();
            }

            if (hipsBone == null && targetAnimator != null && targetAnimator.isHuman)
            {
                hipsBone = targetAnimator.GetBoneTransform(HumanBodyBones.Hips);
            }
            if (chestBone == null && targetAnimator != null && targetAnimator.isHuman)
            {
                chestBone = targetAnimator.GetBoneTransform(HumanBodyBones.Chest);
                if (chestBone == null) chestBone = targetAnimator.GetBoneTransform(HumanBodyBones.Spine);
            }
        }

        private static bool IsManualResetPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.R);
#endif
        }
    }
}
