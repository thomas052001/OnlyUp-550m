using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using ParkourTraps.Traps;

namespace ParkourTraps.Player
{
    /// <summary>
    /// Only Up-style third-person parkour controller using CharacterController.
    /// Features crisp acceleration/deceleration for narrow ledges, camera-relative movement,
    /// Coyote Time, Jump Buffer, asymmetric rise/fall gravity, high air control, dual ground check,
    /// New Input System support (InputSystem_Actions + direct Keyboard/Gamepad fallback),
    /// and seamless integration with PlayerKnockbackReceiver, PlayerRagdollController, and TeleportTo.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public class ThirdPersonParkourController : MonoBehaviour
    {
        [Header("Input (New Input System)")]
        [Tooltip("Optional InputSystem_Actions asset (uses Player/Move, Player/Jump, Player/Sprint). Falls back to Keyboard/Gamepad if null.")]
        [SerializeField] private InputActionAsset inputActions;
        [SerializeField] private string actionMapName = "Player";

        [Header("Movement (Only Up Crisp Control)")]
        [Tooltip("Walk speed (m/s) for precise micro-adjustments on narrow beams/pipes.")]
        [SerializeField] private float walkSpeed = 4.0f;

        [Tooltip("Sprint speed (m/s) while holding Left Shift.")]
        [SerializeField] private float runSpeed = 6.8f;

        [Tooltip("Ground acceleration rate (higher = snappier starts).")]
        [SerializeField] private float groundAcceleration = 26f;

        [Tooltip("Ground deceleration rate (higher = crisp stops without sliding off edges).")]
        [SerializeField] private float groundDeceleration = 34f;

        [Tooltip("Air control factor (0 = none, 1 = full steering in midair for landing on narrow pipes).")]
        [Range(0.1f, 1.0f)]
        [SerializeField] private float airControl = 0.85f;

        [Tooltip("Air acceleration rate when steering midair.")]
        [SerializeField] private float airAcceleration = 18f;

        [Tooltip("Air horizontal braking when releasing movement keys in midair.")]
        [SerializeField] private float airDeceleration = 10f;

        [Tooltip("Smooth turn time (seconds) for character yaw rotation toward move direction.")]
        [SerializeField] private float turnSmoothTime = 0.09f;

        [Header("Jump & Gravity (Higher Jump + Slow-Fall Feel)")]
        [Tooltip("Peak jump height in meters (increased ~24% from 1.65m -> 2.05m).")]
        [SerializeField] private float jumpHeight = 2.05f;

        [Tooltip("Base gravity magnitude (m/s^2, positive value).")]
        [SerializeField] private float baseGravity = 19.6f;

        [Tooltip("Gravity multiplier while ascending and holding Jump.")]
        [SerializeField] private float riseGravityMultiplier = 1.0f;

        [Tooltip("Extra gravity multiplier when releasing Jump early (short hop control).")]
        [SerializeField] private float lowJumpGravityMultiplier = 1.4f;

        [Tooltip("Gravity multiplier while falling (< 1.0 gives a gentle slow-fall descent).")]
        [SerializeField] private float fallGravityMultiplier = 0.72f;

        [Tooltip("Maximum downward fall speed (m/s, positive value) for smooth constant-speed slow landings.")]
        [Min(0.5f)]
        [SerializeField] private float maxFallSpeed = 5.5f;

        [Tooltip("If false (default), trap knockback keeps its crisp original gravity instead of slow-fall gliding.")]
        [SerializeField] private bool applySlowFallDuringKnockback = false;

        [Tooltip("Coyote Time (seconds): allows jumping shortly after stepping off a ledge.")]
        [SerializeField] private float coyoteTime = 0.14f;

        [Tooltip("Jump Buffer (seconds): pressing Space just before landing triggers jump immediately upon touch.")]
        [SerializeField] private float jumpBufferTime = 0.14f;

        [Tooltip("Downward stick velocity while grounded on slopes.")]
        [SerializeField] private float groundStickVelocity = -3.0f;

        [Header("Hard Landing (Height-Based Stand Up Stun)")]
        [Tooltip("Minimum drop height (m) from airborne peak Y to landing Y to trigger Stand Up stun (~1.6x jumpHeight).")]
        [Min(0.5f)]
        [SerializeField] private float hardLandingMinFallHeight = 3.3f;

        [Tooltip("Playback speed multiplier for the Stand Up animation (synced to Animator Float 'StandUpSpeed').")]
        [Min(0.1f)]
        [SerializeField] private float standUpAnimSpeed = 1.2f;

        [Tooltip("Normalized time (0.3 ~ 1.0) of Stand Up at which movement & jump lock is released.")]
        [Range(0.3f, 1.0f)]
        [SerializeField] private float standUpUnlockNormalizedTime = 0.85f;

        [Tooltip("Duration (seconds) to smoothly ramp movement speed from 0 back to normal after Stand Up unlock.")]
        [Min(0f)]
        [SerializeField] private float standUpMoveRampDuration = 0.2f;

        [Tooltip("Length (seconds) of the Stand Up AnimationClip (Standing Up.fbx = 1.65s). Stun duration = (clipLength / standUpAnimSpeed) * standUpUnlockNormalizedTime.")]
        [Min(0.05f)]
        [SerializeField] private float hardLandingClipLength = 1.65f;

        [Header("Ledge Mantle (Auto Grab & Climb)")]
        [Tooltip("Enable automatic ledge mantle when jumping near a climbable platform edge.")]
        [SerializeField] private bool enableLedgeMantle = true;

        [Tooltip("Layers eligible for ledge mantling (defaults to Everything except Ignore Raycast [2] and Player [6]).")]
        [SerializeField] private LayerMask mantleLayerMask = ~((1 << 2) | (1 << 6));

        [Tooltip("Forward probe distance (m) from character center to detect a ledge wall.")]
        [Min(0.2f)]
        [SerializeField] private float mantleCheckDistance = 0.65f;

        [Tooltip("Minimum ledge top height (m) relative to feet (kept above CharacterController.stepOffset = 0.35m).")]
        [Min(0.2f)]
        [SerializeField] private float mantleMinHeight = 0.55f;

        [Tooltip("Maximum ledge top height (m) relative to feet (tuned for 1.80m CharacterController height).")]
        [Min(0.6f)]
        [SerializeField] private float mantleMaxHeight = 2.15f;

        [Tooltip("Horizontal inward offset (m) past the wall face to probe for a flat standing surface.")]
        [Min(0.1f)]
        [SerializeField] private float mantleForwardOffset = 0.35f;

        [Tooltip("Maximum upward vertical velocity (m/s) allowed to start mantling (prevents instant snap right on takeoff).")]
        [SerializeField] private float mantleMaxVerticalVelocity = 2.5f;

        [Tooltip("Duration (seconds) of Phase 1: pulling vertically up to ledge height.")]
        [Min(0.03f)]
        [SerializeField] private float mantleUpDuration = 0.16f;

        [Tooltip("Duration (seconds) of Phase 2: moving forward onto the platform top.")]
        [Min(0.03f)]
        [SerializeField] private float mantleForwardDuration = 0.14f;

        [Tooltip("Cooldown (seconds) after completing or aborting a mantle before another can trigger.")]
        [Min(0f)]
        [SerializeField] private float mantleCooldown = 0.25f;

        [Tooltip("Require player movement input directed toward the wall face to trigger auto mantle.")]
        [SerializeField] private bool requireForwardInput = true;

        [Tooltip("If true, player must also press or hold Jump to trigger ledge mantle.")]
        [SerializeField] private bool requireJumpInput = false;

        [Tooltip("Length (seconds) of the Braced Hang To Crouch AnimationClip (auto-aligned to 1.133s).")]
        [Min(0.05f)]
        [SerializeField] private float mantleClipLength = 1.133f;

        [Tooltip("Automatically sync MantleSpeed = Clamp(mantleClipLength / (mantleUpDuration + mantleForwardDuration), 1.0, 3.5).")]
        [SerializeField] private bool autoSyncMantleAnimSpeed = true;

        [Tooltip("Manual Mantle animation speed multiplier (used when autoSyncMantleAnimSpeed is false).")]
        [Range(0.5f, 4.0f)]
        [SerializeField] private float mantleAnimSpeed = 1.8f;

        [Header("Goal / Victory (Ymca Dance Celebration)")]
        [Tooltip("If true, calling TeleportTo(...) exits Victory state so respawn/reset never stays stuck dancing.")]
        [SerializeField] private bool clearVictoryOnTeleport = true;

        [Header("Dual Ground Detection")]
        [Tooltip("Layers considered walkable ground/platforms.")]
        [SerializeField] private LayerMask groundLayers = ~0;

        [Tooltip("Vertical offset from feet for ground SphereCheck.")]
        [SerializeField] private float groundCheckOffset = 0.06f;

        [Tooltip("Radius of ground SphereCheck (slightly smaller than CharacterController.radius).")]
        [SerializeField] private float groundCheckRadius = 0.27f;

        [Header("References")]
        [SerializeField] private Transform cameraTransform;
        [SerializeField] private Animator targetAnimator;

        [Header("Animator Parameters")]
        [SerializeField] private string speedParam = "Speed";
        [SerializeField] private string isGroundedParam = "IsGrounded";
        [SerializeField] private string verticalVelocityParam = "VerticalVelocity";
        [SerializeField] private string isWalkingBoolParam = "IsWalking";
        [SerializeField] private string jumpTriggerParam = "Jump";
        [SerializeField] private string hardLandTriggerParam = "HardLand";
        [SerializeField] private string isHardLandingBoolParam = "IsHardLanding";
        [SerializeField] private string standUpSpeedFloatParam = "StandUpSpeed";
        [SerializeField] private string isMantlingBoolParam = "IsMantling";
        [SerializeField] private string mantleTriggerParam = "Mantle";
        [SerializeField] private string mantleSpeedFloatParam = "MantleSpeed";
        [SerializeField] private string nextIdleTriggerParam = "NextIdle";
        [SerializeField] private string goalReachedTriggerParam = "GoalReached";
        [SerializeField] private string isVictoryBoolParam = "IsVictory";
        [SerializeField] private float animSpeedDampTime = 0.08f;

        private CharacterController _cc;
        private PlayerKnockbackReceiver _knockbackReceiver;
        private PlayerRagdollController _ragdollController;

#if ENABLE_INPUT_SYSTEM
        private InputAction _moveAction;
        private InputAction _jumpAction;
        private InputAction _sprintAction;
#endif

        private Vector3 _horizontalVelocity;
        private float _verticalVelocity;
        private float _turnSmoothVelocity;
        private float _coyoteTimer;
        private float _jumpBufferTimer;
        private bool _isGrounded;
        private bool _wasGrounded;
        private bool _isSprinting;

        // Height-based hard landing stun state
        private float _airbornePeakY;
        private float _lastFallHeight;
        private bool _isHardLandingStunned;
        private float _hardLandingStunTimer;
        private float _standUpMoveRampTimer;

        // Two-phase Ledge Mantle state
        private bool _isMantling;
        private int _mantlePhase;
        private float _mantlePhaseTimer;
        private float _mantleCooldownTimer;
        private Vector3 _mantleStartPos;
        private Vector3 _mantleUpPos;
        private Vector3 _mantlePhase2StartPos;
        private Vector3 _mantleEndPos;

        // Goal / Victory state
        private bool _isVictory;

        /// <summary>True when external game flow (StartScreen / Finished UI) locks movement and jump input.</summary>
        public bool ExternalControlsLocked { get; set; }

        // Cached animator parameter availability so missing params never spam console warnings
        private int _speedHash;
        private int _groundedHash;
        private int _vertVelHash;
        private int _isWalkingHash;
        private int _jumpTrigHash;
        private int _hardLandTrigHash;
        private int _isHardLandingHash;
        private int _standUpSpeedHash;
        private int _isMantlingHash;
        private int _mantleTrigHash;
        private int _mantleSpeedHash;
        private int _nextIdleTrigHash;
        private int _goalReachedTrigHash;
        private int _isVictoryHash;
        private bool _hasSpeedParam;
        private bool _hasGroundedParam;
        private bool _hasVertVelParam;
        private bool _hasIsWalkingParam;
        private bool _hasJumpTrigger;
        private bool _hasHardLandTrigger;
        private bool _hasIsHardLandingParam;
        private bool _hasStandUpSpeedParam;
        private bool _hasIsMantlingParam;
        private bool _hasMantleTrigger;
        private bool _hasMantleSpeedParam;
        private bool _hasNextIdleTrigger;
        private bool _hasGoalReachedTrigger;
        private bool _hasIsVictoryParam;

        public bool IsGrounded => _isGrounded;
        public bool IsSprinting => _isSprinting;
        public bool IsHardLandingStunned => _isHardLandingStunned;
        public bool IsMantling => _isMantling;
        public bool IsVictory => _isVictory;
        public float LastFallHeight => _lastFallHeight;
        public float HorizontalSpeed => new Vector3(_horizontalVelocity.x, 0f, _horizontalVelocity.z).magnitude;
        public float VerticalVelocity => _verticalVelocity;
        public float WalkSpeed { get => walkSpeed; set => walkSpeed = value; }
        public float RunSpeed { get => runSpeed; set => runSpeed = value; }

        public void SetInputActions(InputActionAsset asset)
        {
            inputActions = asset;
        }

        public void SetReferences(Transform camTransform, Animator anim)
        {
            cameraTransform = camTransform;
            targetAnimator = anim;
        }

        private void Awake()
        {
            _cc = GetComponent<CharacterController>();
            _knockbackReceiver = GetComponent<PlayerKnockbackReceiver>();
            _ragdollController = GetComponent<PlayerRagdollController>();

            if (targetAnimator == null)
            {
                targetAnimator = GetComponentInChildren<Animator>();
            }

            if (targetAnimator != null)
            {
                // Ensure Animator root motion never interferes with deterministic parkour distances
                targetAnimator.applyRootMotion = false;
            }

            CacheAnimatorParams();
            BindInputActions();

            _airbornePeakY = transform.position.y;
            _wasGrounded = true;
        }

        private void OnEnable()
        {
#if ENABLE_INPUT_SYSTEM
            _moveAction?.Enable();
            _jumpAction?.Enable();
            _sprintAction?.Enable();
#endif
            // Reset peak Y and clear any residual stun/mantle when re-enabled (e.g., after ragdoll recovery)
            ClearHardLandingState(resetPeakY: true);
            AbortMantle(resetPeakY: true, applyCooldown: false);
        }

        private void OnDisable()
        {
#if ENABLE_INPUT_SYSTEM
            _moveAction?.Disable();
            _jumpAction?.Disable();
            _sprintAction?.Disable();
#endif
            if (_isMantling)
            {
                AbortMantle(resetPeakY: true, applyCooldown: false);
            }
            if (_isHardLandingStunned || (_ragdollController != null && _ragdollController.IsRagdollActive))
            {
                ClearHardLandingState(resetPeakY: true);
            }
        }

        private void Start()
        {
            if (cameraTransform == null && Camera.main != null)
            {
                cameraTransform = Camera.main.transform;
            }

            if (targetAnimator != null)
            {
                targetAnimator.applyRootMotion = false;
                CacheAnimatorParams();
                SyncStandUpSpeedParameter();
                SyncMantleSpeedParameter();
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, false);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, false);
                if (_hasMantleTrigger) targetAnimator.ResetTrigger(_mantleTrigHash);
                if (_hasIsVictoryParam) targetAnimator.SetBool(_isVictoryHash, false);
                if (_hasGoalReachedTrigger) targetAnimator.ResetTrigger(_goalReachedTrigHash);
            }

            _airbornePeakY = transform.position.y;
            _wasGrounded = CheckGrounded();
        }

        private void Update()
        {
            // Check ragdoll BEFORE CharacterController.enabled guard so disabling CC during ragdoll still clears stun/mantle/victory
            if (_ragdollController != null && _ragdollController.IsRagdollActive)
            {
                ClearHardLandingState(resetPeakY: true);
                if (_isMantling)
                {
                    AbortMantle(resetPeakY: true, applyCooldown: true);
                }
                if (_isVictory)
                {
                    ExitVictory();
                }
                return;
            }

            if (!_cc.enabled)
                return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (cameraTransform == null && Camera.main != null)
            {
                cameraTransform = Camera.main.transform;
            }

            if (_mantleCooldownTimer > 0f)
            {
                _mantleCooldownTimer = Mathf.Max(0f, _mantleCooldownTimer - dt);
            }

            bool suppressGroundSnap = _knockbackReceiver != null && _knockbackReceiver.SuppressGroundSnap;
            bool isKnockedBack = _knockbackReceiver != null && _knockbackReceiver.IsKnockedBack;
            bool isGettingUp = _ragdollController != null && _ragdollController.IsGettingUp;

            // Active two-phase Ledge Mantle execution (immediately aborted if external knockback or ragdoll get-up activates)
            if (_isMantling)
            {
                if (isKnockedBack || isGettingUp)
                {
                    AbortMantle(resetPeakY: true, applyCooldown: true);
                }
                else
                {
                    UpdateMantle(dt);
                    return;
                }
            }

            bool rawGrounded = CheckGrounded();
            _isGrounded = rawGrounded && !suppressGroundSnap;

            // Track airborne peak Y and evaluate height-based hard landing on touch-down
            if (isGettingUp)
            {
                _airbornePeakY = transform.position.y;
                _horizontalVelocity = Vector3.zero;
                if (_isHardLandingStunned)
                {
                    ClearHardLandingState(resetPeakY: true);
                }
            }
            else if (!_isGrounded)
            {
                _airbornePeakY = Mathf.Max(_airbornePeakY, transform.position.y);

                // If player slips off a ledge while in Stand Up stun, release stun so they fall cleanly without locking up
                if (_isHardLandingStunned && _verticalVelocity < -0.35f)
                {
                    ClearHardLandingState(resetPeakY: false);
                }
            }
            else if (!_wasGrounded)
            {
                float fallHeight = Mathf.Max(0f, _airbornePeakY - transform.position.y);
                _lastFallHeight = fallHeight;
                _airbornePeakY = transform.position.y;

                if (!isKnockedBack && !_isVictory && fallHeight >= hardLandingMinFallHeight)
                {
                    StartHardLandingStun();
                }
            }
            else
            {
                _airbornePeakY = transform.position.y;
            }

            // Countdown hard landing stun and post-stun movement ramp
            if (_isHardLandingStunned)
            {
                _hardLandingStunTimer -= dt;
                if (_hardLandingStunTimer <= 0f)
                {
                    FinishHardLandingStun();
                }
            }
            else if (_standUpMoveRampTimer > 0f)
            {
                _standUpMoveRampTimer = Mathf.Max(0f, _standUpMoveRampTimer - dt);
            }

            bool controlsLocked = _isHardLandingStunned || _isVictory || isGettingUp || ExternalControlsLocked;

            // Update Coyote Time
            if (_isGrounded && !controlsLocked)
            {
                _coyoteTimer = coyoteTime;
            }
            else
            {
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - dt);
            }

            // Read Inputs (New Input System) — locked while hard landing stunned or celebrating victory
            Vector2 moveInput = controlsLocked ? Vector2.zero : ReadMoveInput();
            bool jumpPressed = !controlsLocked && ReadJumpPressed();
            bool jumpHeld = !controlsLocked && ReadJumpHeld();
            bool sprintHeld = !controlsLocked && ReadSprintHeld();

            // Update Jump Buffer
            if (controlsLocked)
            {
                _jumpBufferTimer = 0f;
            }
            else if (jumpPressed)
            {
                _jumpBufferTimer = jumpBufferTime;
            }
            else
            {
                _jumpBufferTimer = Mathf.Max(0f, _jumpBufferTimer - dt);
            }

            // 1. Horizontal Movement (Camera-relative + crisp accel/decel + post-stun ramp)
            Vector3 desiredDir = ComputeCameraRelativeDirection(moveInput);
            bool hasMoveInput = desiredDir.sqrMagnitude > 0.001f;

            // Ledge Mantle detection when airborne near a platform edge (never during stun/victory/ragdoll/knockback/cooldown)
            if (enableLedgeMantle &&
                !_isGrounded &&
                !_isMantling &&
                _mantleCooldownTimer <= 0f &&
                !controlsLocked &&
                !isKnockedBack &&
                !suppressGroundSnap &&
                _verticalVelocity <= mantleMaxVerticalVelocity)
            {
                bool jumpReqSatisfied = !requireJumpInput || jumpPressed || jumpHeld;
                if (jumpReqSatisfied && TryDetectAndStartMantle(desiredDir, hasMoveInput))
                {
                    UpdateMantle(dt);
                    return;
                }
            }

            _isSprinting = sprintHeld && hasMoveInput;

            float targetSpeed = hasMoveInput ? (_isSprinting ? runSpeed : walkSpeed) : 0f;
            if (!controlsLocked && _standUpMoveRampTimer > 0f && standUpMoveRampDuration > 0.0001f)
            {
                float rampFactor = Mathf.Clamp01(1f - (_standUpMoveRampTimer / standUpMoveRampDuration));
                targetSpeed *= rampFactor;
            }

            Vector3 targetHorizVel = desiredDir * targetSpeed;

            if (_isGrounded)
            {
                float rate = hasMoveInput ? groundAcceleration : groundDeceleration;
                _horizontalVelocity = Vector3.MoveTowards(_horizontalVelocity, targetHorizVel, rate * dt);
            }
            else
            {
                // High air control for Only Up precision landings
                float rate = (hasMoveInput ? airAcceleration : airDeceleration) * airControl;
                _horizontalVelocity = Vector3.MoveTowards(_horizontalVelocity, targetHorizVel, rate * dt);
            }

            // Smoothly rotate character to face movement direction
            if (hasMoveInput)
            {
                float targetAngle = Mathf.Atan2(desiredDir.x, desiredDir.z) * Mathf.Rad2Deg;
                float smoothAngle = Mathf.SmoothDampAngle(transform.eulerAngles.y, targetAngle, ref _turnSmoothVelocity, turnSmoothTime);
                transform.rotation = Quaternion.Euler(0f, smoothAngle, 0f);
            }

            // 2. Grounding & Jump Execution (Coyote Time + Jump Buffer)
            if (_isGrounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = groundStickVelocity;
            }

            bool jumpedThisFrame = false;
            bool canJump = !controlsLocked && _coyoteTimer > 0f && !suppressGroundSnap;
            if (_jumpBufferTimer > 0f && canJump)
            {
                // v = sqrt(2 * g * h)
                float effectiveRiseG = baseGravity * riseGravityMultiplier;
                _verticalVelocity = Mathf.Sqrt(2f * effectiveRiseG * jumpHeight);
                _coyoteTimer = 0f;
                _jumpBufferTimer = 0f;
                _isGrounded = false;
                jumpedThisFrame = true;

                if (_hasJumpTrigger && targetAnimator != null && targetAnimator.enabled)
                {
                    targetAnimator.SetTrigger(_jumpTrigHash);
                }
            }

            // Clear any unconsumed Jump trigger when falling or landing without jumping so landing never auto-jumps
            if (!jumpedThisFrame && _hasJumpTrigger && targetAnimator != null && targetAnimator.enabled)
            {
                if ((!_wasGrounded && _isGrounded) || (!_isGrounded && _verticalVelocity < -0.5f))
                {
                    targetAnimator.ResetTrigger(_jumpTrigHash);
                }
            }

            // If knockback just launched us off the floor, clear negative stick velocity so we don't fight knockback
            if (suppressGroundSnap && _verticalVelocity < 0f)
            {
                _verticalVelocity = 0f;
            }

            // 3. Asymmetric Gravity (crisp rise, gentle slow-fall capped at -maxFallSpeed when airborne)
            float gravMult;
            if (_verticalVelocity < 0f)
            {
                gravMult = fallGravityMultiplier;
            }
            else if (_verticalVelocity > 0f && !jumpHeld)
            {
                gravMult = lowJumpGravityMultiplier;
            }
            else
            {
                gravMult = riseGravityMultiplier;
            }

            _verticalVelocity -= baseGravity * gravMult * dt;
            if (!_isGrounded && _verticalVelocity < 0f)
            {
                float fallCap = Mathf.Max(0.5f, maxFallSpeed);
                if (_verticalVelocity < -fallCap)
                {
                    _verticalVelocity = -fallCap;
                }
            }

            // 4. Integrate Knockback Receiver (single unified CharacterController.Move call)
            Vector3 knockbackVel = Vector3.zero;
            float playerControlScale = 1f;
            if (_knockbackReceiver != null)
            {
                knockbackVel = _knockbackReceiver.ConsumeKnockbackVelocity(dt, rawGrounded);
                if (_knockbackReceiver.IsKnockedBack)
                {
                    playerControlScale = 0.35f;
                    // Avoid double gravity while knockback arc controls vertical motion
                    _verticalVelocity = Mathf.Min(_verticalVelocity, 0f);
                }
            }

            Vector3 finalVelocity = _horizontalVelocity * playerControlScale;
            if (_knockbackReceiver != null && _knockbackReceiver.IsKnockedBack)
            {
                Vector3 kbToApply = knockbackVel;
                if (applySlowFallDuringKnockback && !_isGrounded && kbToApply.y < -Mathf.Max(0.5f, maxFallSpeed))
                {
                    kbToApply.y = -Mathf.Max(0.5f, maxFallSpeed);
                }
                finalVelocity += kbToApply;
            }
            else
            {
                finalVelocity.y = _verticalVelocity;
                finalVelocity += knockbackVel;
            }

            CollisionFlags flags = _cc.Move(finalVelocity * dt);

            // Cancel upward velocity cleanly when bonking head on an overhead ceiling/platform
            if ((flags & CollisionFlags.Above) != 0 && _verticalVelocity > 0f)
            {
                _verticalVelocity = 0f;
            }

            _wasGrounded = _isGrounded;

            // 5. Update Animator parameters
            UpdateAnimator(dt);
        }

        /// <summary>
        /// Safely teleports the player to a new position and rotation (for checkpoints, fall respawn, or ragdoll recovery).
        /// Properly disables/re-enables CharacterController and zeroes all residual velocities.
        /// </summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            bool wasEnabled = _cc != null && _cc.enabled;
            if (wasEnabled) _cc.enabled = false;

            transform.SetPositionAndRotation(position, rotation);
            _horizontalVelocity = Vector3.zero;
            _verticalVelocity = 0f;
            _coyoteTimer = 0f;
            _jumpBufferTimer = 0f;
            _turnSmoothVelocity = 0f;

            if (_knockbackReceiver != null)
            {
                _knockbackReceiver.ResetKnockback();
            }

            // Clear any hard landing stun / active mantle / ragdoll get-up / victory & reset airborne peak Y to destination
            ClearHardLandingState(resetPeakY: false);
            AbortMantle(resetPeakY: false, applyCooldown: false);
            if (_ragdollController != null)
            {
                _ragdollController.CancelGetUpAnimation();
            }
            if (clearVictoryOnTeleport)
            {
                ExitVictory();
            }
            _mantleCooldownTimer = 0f;
            _airbornePeakY = position.y;
            _wasGrounded = true;

            // Clear animator speed & triggers cleanly so ragdoll recovery/teleport immediately enters default Idle
            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasSpeedParam) targetAnimator.SetFloat(_speedHash, 0f);
                if (_hasGroundedParam) targetAnimator.SetBool(_groundedHash, true);
                if (_hasVertVelParam) targetAnimator.SetFloat(_vertVelHash, 0f);
                if (_hasIsWalkingParam) targetAnimator.SetBool(_isWalkingHash, false);
                if (_hasJumpTrigger) targetAnimator.ResetTrigger(_jumpTrigHash);
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, false);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, false);
                if (_hasMantleTrigger) targetAnimator.ResetTrigger(_mantleTrigHash);
                if (_hasNextIdleTrigger) targetAnimator.ResetTrigger(_nextIdleTrigHash);
                if (clearVictoryOnTeleport)
                {
                    if (_hasIsVictoryParam) targetAnimator.SetBool(_isVictoryHash, false);
                    if (_hasGoalReachedTrigger) targetAnimator.ResetTrigger(_goalReachedTrigHash);
                }
                SyncStandUpSpeedParameter();
                SyncMantleSpeedParameter();
            }

            Physics.SyncTransforms();

            if (wasEnabled) _cc.enabled = true;
        }

        /// <summary>
        /// Triggers the Goal / Victory celebration (Ymca Dance), cleanly interrupting mantle/hard-landing
        /// and locking movement & jump inputs while keeping ground gravity active.
        /// </summary>
        [ContextMenu("Test Enter Victory")]
        public void EnterVictory()
        {
            if (_isMantling)
            {
                AbortMantle(resetPeakY: true, applyCooldown: false);
            }
            if (_ragdollController != null)
            {
                _ragdollController.CancelGetUpAnimation();
            }
            ClearHardLandingState(resetPeakY: true);

            _isVictory = true;
            _horizontalVelocity = Vector3.zero;
            _coyoteTimer = 0f;
            _jumpBufferTimer = 0f;
            _isSprinting = false;

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasJumpTrigger) targetAnimator.ResetTrigger(_jumpTrigHash);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
                if (_hasMantleTrigger) targetAnimator.ResetTrigger(_mantleTrigHash);
                if (_hasNextIdleTrigger) targetAnimator.ResetTrigger(_nextIdleTrigHash);
                if (_hasSpeedParam) targetAnimator.SetFloat(_speedHash, 0f);
                if (_hasIsWalkingParam) targetAnimator.SetBool(_isWalkingHash, false);
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, false);
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, false);
                if (_hasIsVictoryParam) targetAnimator.SetBool(_isVictoryHash, true);
                if (_hasGoalReachedTrigger) targetAnimator.SetTrigger(_goalReachedTrigHash);
            }
        }

        /// <summary>
        /// Exits Goal / Victory celebration, returning cleanly to default Idle and restoring player controls.
        /// </summary>
        [ContextMenu("Test Exit Victory")]
        public void ExitVictory()
        {
            _isVictory = false;

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsVictoryParam) targetAnimator.SetBool(_isVictoryHash, false);
                if (_hasGoalReachedTrigger) targetAnimator.ResetTrigger(_goalReachedTrigHash);
            }
        }

        /// <summary>
        /// Dual ground check combining CharacterController.isGrounded and a foot SphereCheck
        /// (ignoring self/ragdoll colliders) to prevent false airborne states on seams or slopes.
        /// </summary>
        private bool CheckGrounded()
        {
            if (_cc.isGrounded)
                return true;

            // Do not consider grounded while moving rapidly upward
            if (_verticalVelocity > 0.25f)
                return false;

            // Account for CharacterController.skinWidth so the foot probe reaches cleanly below flat ground (Y = 0)
            // instead of hovering 2cm above the floor and causing grounded/ungrounded micro-flicker.
            float skin = _cc != null ? _cc.skinWidth : 0.08f;
            float probeDepth = groundCheckOffset + skin;
            Vector3 sphereCenter = transform.position + Vector3.up * (groundCheckRadius - probeDepth);
            Collider[] hits = Physics.OverlapSphere(sphereCenter, groundCheckRadius, groundLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                if (hits[i] != null && !hits[i].transform.IsChildOf(transform))
                {
                    return true;
                }
            }
            return false;
        }

        private Vector3 ComputeCameraRelativeDirection(Vector2 input)
        {
            if (input.sqrMagnitude < 0.0001f)
                return Vector3.zero;

            Vector3 forward = Vector3.forward;
            Vector3 right = Vector3.right;
            if (cameraTransform != null)
            {
                forward = cameraTransform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude > 0.0001f) forward.Normalize();
                else forward = Vector3.forward;

                right = cameraTransform.right;
                right.y = 0f;
                if (right.sqrMagnitude > 0.0001f) right.Normalize();
                else right = Vector3.right;
            }

            Vector3 dir = forward * input.y + right * input.x;
            if (dir.sqrMagnitude > 1f) dir.Normalize();
            return dir;
        }

        private void StartHardLandingStun()
        {
            _isHardLandingStunned = true;
            _standUpMoveRampTimer = 0f;
            _horizontalVelocity = Vector3.zero;
            _jumpBufferTimer = 0f;
            _coyoteTimer = 0f;

            float effectiveSpeed = Mathf.Max(0.1f, standUpAnimSpeed);
            float clipLen = Mathf.Max(0.05f, hardLandingClipLength);
            float unlockNorm = Mathf.Clamp(standUpUnlockNormalizedTime, 0.3f, 1.0f);
            _hardLandingStunTimer = (clipLen / effectiveSpeed) * unlockNorm;

            if (targetAnimator != null && targetAnimator.enabled && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasStandUpSpeedParam) targetAnimator.SetFloat(_standUpSpeedHash, effectiveSpeed);
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, true);
                if (_hasHardLandTrigger) targetAnimator.SetTrigger(_hardLandTrigHash);
                if (_hasSpeedParam) targetAnimator.SetFloat(_speedHash, 0f);
                if (_hasIsWalkingParam) targetAnimator.SetBool(_isWalkingHash, false);
                if (_hasJumpTrigger) targetAnimator.ResetTrigger(_jumpTrigHash);
            }
        }

        private void FinishHardLandingStun()
        {
            _isHardLandingStunned = false;
            _hardLandingStunTimer = 0f;
            _standUpMoveRampTimer = Mathf.Max(0f, standUpMoveRampDuration);

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, false);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
            }
        }

        private void ClearHardLandingState(bool resetPeakY)
        {
            _isHardLandingStunned = false;
            _hardLandingStunTimer = 0f;
            _standUpMoveRampTimer = 0f;

            if (resetPeakY)
            {
                _airbornePeakY = transform.position.y;
            }

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsHardLandingParam) targetAnimator.SetBool(_isHardLandingHash, false);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
            }
        }

        private void SyncStandUpSpeedParameter()
        {
            if (_hasStandUpSpeedParam && targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                targetAnimator.SetFloat(_standUpSpeedHash, Mathf.Max(0.1f, standUpAnimSpeed));
            }
        }

        private float ComputeEffectiveMantleAnimSpeed()
        {
            if (!autoSyncMantleAnimSpeed)
            {
                return Mathf.Max(0.1f, mantleAnimSpeed);
            }
            float totalDuration = Mathf.Max(0.05f, mantleUpDuration + mantleForwardDuration);
            float clipLen = Mathf.Max(0.05f, mantleClipLength);
            return Mathf.Clamp(clipLen / totalDuration, 1.0f, 3.5f);
        }

        private void SyncMantleSpeedParameter()
        {
            if (_hasMantleSpeedParam && targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                targetAnimator.SetFloat(_mantleSpeedHash, ComputeEffectiveMantleAnimSpeed());
            }
        }

        private bool TryDetectAndStartMantle(Vector3 desiredDir, bool hasMoveInput)
        {
            if (requireForwardInput && !hasMoveInput)
                return false;

            float minH = Mathf.Max(0.2f, mantleMinHeight);
            float maxH = Mathf.Max(minH + 0.1f, mantleMaxHeight);
            Vector3 probeDir = hasMoveInput ? desiredDir : transform.forward;
            probeDir.y = 0f;
            if (probeDir.sqrMagnitude < 0.0001f)
                probeDir = transform.forward;
            probeDir.Normalize();

            // Probe multiple heights across [minH, maxH] so thin ledges, mid walls, and high platforms are all caught reliably
            float midLow = Mathf.Lerp(minH, maxH, 0.35f);
            float midHigh = Mathf.Lerp(minH, maxH, 0.70f);
            float highProbe = Mathf.Max(minH + 0.05f, maxH - 0.15f);
            float[] probeHeights = { highProbe, midHigh, midLow, minH + 0.05f };

            RaycastHit bestWallHit = default;
            bool foundWall = false;
            float bestWallDist = float.MaxValue;

            for (int p = 0; p < probeHeights.Length; p++)
            {
                Vector3 origin = transform.position + Vector3.up * probeHeights[p];
                RaycastHit[] hits = Physics.RaycastAll(origin, probeDir, mantleCheckDistance, mantleLayerMask, QueryTriggerInteraction.Ignore);
                if (hits == null || hits.Length == 0)
                    continue;

                for (int i = 0; i < hits.Length; i++)
                {
                    RaycastHit h = hits[i];
                    if (h.collider == null || h.transform.IsChildOf(transform))
                        continue;
                    if (h.distance >= bestWallDist)
                        continue;
                    if (IsTrapOrDynamicCollider(h.collider))
                        continue;
                    // Wall must be approximately vertical
                    if (Mathf.Abs(h.normal.y) >= 0.35f)
                        continue;

                    bestWallDist = h.distance;
                    bestWallHit = h;
                    foundWall = true;
                }
            }

            if (!foundWall)
                return false;

            Vector3 wallInward = new Vector3(-bestWallHit.normal.x, 0f, -bestWallHit.normal.z);
            if (wallInward.sqrMagnitude < 0.0001f)
                return false;
            wallInward.Normalize();

            if (requireForwardInput && Vector3.Dot(desiredDir, wallInward) <= 0.35f)
                return false;

            // Downward probe slightly inside the wall to locate the flat ledge top surface
            float feetY = transform.position.y;
            float topRayStartY = feetY + maxH + 0.25f;
            float topRayLength = (maxH - minH) + 0.50f;
            Vector3 topOrigin = new Vector3(
                bestWallHit.point.x + wallInward.x * mantleForwardOffset,
                topRayStartY,
                bestWallHit.point.z + wallInward.z * mantleForwardOffset);

            RaycastHit[] topHits = Physics.RaycastAll(topOrigin, Vector3.down, topRayLength, mantleLayerMask, QueryTriggerInteraction.Ignore);
            if (topHits == null || topHits.Length == 0)
                return false;

            RaycastHit bestTopHit = default;
            bool foundTop = false;
            float bestTopY = float.MinValue;

            for (int i = 0; i < topHits.Length; i++)
            {
                RaycastHit th = topHits[i];
                if (th.collider == null || th.transform.IsChildOf(transform))
                    continue;
                if (IsTrapOrDynamicCollider(th.collider))
                    continue;
                // Surface must be flat enough to stand on
                if (th.normal.y < 0.7f)
                    continue;

                float ledgeHeight = th.point.y - feetY;
                if (ledgeHeight < minH || ledgeHeight > maxH)
                    continue;

                if (th.point.y > bestTopY)
                {
                    bestTopY = th.point.y;
                    bestTopHit = th;
                    foundTop = true;
                }
            }

            if (!foundTop)
                return false;

            // Verify standing headroom at the landing point using a slightly shrunk capsule ignoring self & triggers
            float skin = _cc != null ? _cc.skinWidth : 0.08f;
            Vector3 endPos = new Vector3(bestTopHit.point.x, bestTopHit.point.y + Mathf.Max(0.02f, skin * 0.5f), bestTopHit.point.z);
            if (!HasStandingClearance(endPos))
                return false;

            // All checks passed: begin two-phase smooth Ledge Mantle
            StartMantle(bestTopHit.point, endPos, wallInward);
            return true;
        }

        private bool IsTrapOrDynamicCollider(Collider col)
        {
            if (col == null)
                return true;

            // Ignore dynamic rigidbodies (e.g., rolling logs, physics props)
            if (col.attachedRigidbody != null && !col.attachedRigidbody.isKinematic)
                return true;

            // Ignore any trap object or child of a trap component
            if (col.GetComponentInParent<TrapBase>() != null)
                return true;
            if (col.GetComponentInParent<MovingTrap>() != null)
                return true;
            if (col.GetComponentInParent<RollingLogSpawner>() != null)
                return true;

            return false;
        }

        private bool HasStandingClearance(Vector3 landingFootPos)
        {
            float ccRadius = _cc != null ? _cc.radius : 0.32f;
            float ccHeight = _cc != null ? _cc.height : 1.8f;
            float checkRadius = Mathf.Max(0.1f, ccRadius * 0.85f);

            // Lift bottom hemisphere slightly above landing surface so we don't collide with the platform top itself
            Vector3 capBottom = landingFootPos + Vector3.up * (checkRadius + 0.05f);
            Vector3 capTop = landingFootPos + Vector3.up * Mathf.Max(checkRadius + 0.1f, ccHeight - checkRadius);

            Collider[] overlaps = Physics.OverlapCapsule(capBottom, capTop, checkRadius, mantleLayerMask, QueryTriggerInteraction.Ignore);
            if (overlaps == null || overlaps.Length == 0)
                return true;

            for (int i = 0; i < overlaps.Length; i++)
            {
                if (overlaps[i] != null && !overlaps[i].transform.IsChildOf(transform))
                {
                    return false;
                }
            }
            return true;
        }

        private void StartMantle(Vector3 topPoint, Vector3 endPos, Vector3 wallInward)
        {
            _isMantling = true;
            _mantlePhase = 0;
            _mantlePhaseTimer = 0f;

            _verticalVelocity = 0f;
            _horizontalVelocity = Vector3.zero;
            _coyoteTimer = 0f;
            _jumpBufferTimer = 0f;
            _isGrounded = false;

            // Face horizontally into the ledge wall
            transform.rotation = Quaternion.LookRotation(wallInward, Vector3.up);

            _mantleStartPos = transform.position;
            _mantleUpPos = new Vector3(transform.position.x, topPoint.y + 0.05f, transform.position.z);
            _mantlePhase2StartPos = _mantleUpPos;
            _mantleEndPos = endPos;
            _airbornePeakY = transform.position.y;

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasJumpTrigger) targetAnimator.ResetTrigger(_jumpTrigHash);
                if (_hasHardLandTrigger) targetAnimator.ResetTrigger(_hardLandTrigHash);
                if (_hasNextIdleTrigger) targetAnimator.ResetTrigger(_nextIdleTrigHash);
                if (_hasSpeedParam) targetAnimator.SetFloat(_speedHash, 0f);
                if (_hasIsWalkingParam) targetAnimator.SetBool(_isWalkingHash, false);
                if (_hasMantleSpeedParam) targetAnimator.SetFloat(_mantleSpeedHash, ComputeEffectiveMantleAnimSpeed());
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, true);
                if (_hasMantleTrigger) targetAnimator.SetTrigger(_mantleTrigHash);
            }
        }

        private void UpdateMantle(float dt)
        {
            if (_mantlePhase == 0)
            {
                _mantlePhaseTimer += dt;
                float dur = Mathf.Max(0.01f, mantleUpDuration);
                float t = Mathf.Clamp01(_mantlePhaseTimer / dur);
                float smoothT = Mathf.SmoothStep(0f, 1f, t);

                Vector3 target = Vector3.Lerp(_mantleStartPos, _mantleUpPos, smoothT);
                _cc.Move(target - transform.position);

                if (t >= 1f)
                {
                    _mantlePhase = 1;
                    _mantlePhaseTimer = 0f;
                    _mantlePhase2StartPos = transform.position;
                }
            }
            else
            {
                _mantlePhaseTimer += dt;
                float dur = Mathf.Max(0.01f, mantleForwardDuration);
                float t = Mathf.Clamp01(_mantlePhaseTimer / dur);
                float smoothT = Mathf.SmoothStep(0f, 1f, t);

                Vector3 target = Vector3.Lerp(_mantlePhase2StartPos, _mantleEndPos, smoothT);
                _cc.Move(target - transform.position);

                if (t >= 1f)
                {
                    FinishMantle();
                }
            }

            _airbornePeakY = transform.position.y;
            UpdateAnimator(dt);
        }

        private void FinishMantle()
        {
            _isMantling = false;
            _mantlePhase = 0;
            _mantlePhaseTimer = 0f;
            _mantleCooldownTimer = Mathf.Max(0f, mantleCooldown);

            _horizontalVelocity = Vector3.zero;
            _verticalVelocity = -1.0f;
            _airbornePeakY = transform.position.y;
            _isGrounded = CheckGrounded();
            _wasGrounded = true;

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, false);
                if (_hasMantleTrigger) targetAnimator.ResetTrigger(_mantleTrigHash);
                if (_hasJumpTrigger) targetAnimator.ResetTrigger(_jumpTrigHash);
            }
        }

        private void AbortMantle(bool resetPeakY, bool applyCooldown)
        {
            _isMantling = false;
            _mantlePhase = 0;
            _mantlePhaseTimer = 0f;

            if (applyCooldown)
            {
                _mantleCooldownTimer = Mathf.Max(0f, mantleCooldown);
            }
            if (resetPeakY)
            {
                _airbornePeakY = transform.position.y;
            }

            if (targetAnimator != null && targetAnimator.runtimeAnimatorController != null)
            {
                if (_hasIsMantlingParam) targetAnimator.SetBool(_isMantlingHash, false);
                if (_hasMantleTrigger) targetAnimator.ResetTrigger(_mantleTrigHash);
            }
        }

        private void UpdateAnimator(float dt)
        {
            if (targetAnimator == null || !targetAnimator.enabled || targetAnimator.runtimeAnimatorController == null)
                return;

            // Ensure Animator Root Motion always stays disabled so movement & jump arcs remain code-driven
            if (targetAnimator.applyRootMotion)
            {
                targetAnimator.applyRootMotion = false;
            }

            bool isGettingUp = _ragdollController != null && _ragdollController.IsGettingUp;
            float horizSpeed = (_isHardLandingStunned || _isMantling || _isVictory || isGettingUp) ? 0f : HorizontalSpeed;
            if (horizSpeed < 0.05f)
            {
                horizSpeed = 0f;
            }

            if (_hasSpeedParam)
            {
                // Snap immediately to 0 once horizontal velocity stops (< 0.05) or during stun/mantle/victory
                if (horizSpeed == 0f)
                {
                    targetAnimator.SetFloat(_speedHash, 0f);
                }
                else
                {
                    targetAnimator.SetFloat(_speedHash, horizSpeed, animSpeedDampTime, dt);
                }
            }
            if (_hasGroundedParam)
            {
                targetAnimator.SetBool(_groundedHash, _isGrounded);
            }
            if (_hasVertVelParam)
            {
                float reportedVy = _isMantling
                    ? 0f
                    : (_knockbackReceiver != null && _knockbackReceiver.IsKnockedBack)
                        ? _knockbackReceiver.KnockbackVelocity.y
                        : _verticalVelocity;
                targetAnimator.SetFloat(_vertVelHash, reportedVy);
            }
            if (_hasIsWalkingParam)
            {
                targetAnimator.SetBool(_isWalkingHash, !_isHardLandingStunned && !_isMantling && !_isVictory && !isGettingUp && _isGrounded && horizSpeed > 0.1f);
            }
            if (_hasIsHardLandingParam)
            {
                targetAnimator.SetBool(_isHardLandingHash, _isHardLandingStunned);
            }
            if (_hasIsMantlingParam)
            {
                targetAnimator.SetBool(_isMantlingHash, _isMantling);
            }
            if (_hasIsVictoryParam)
            {
                targetAnimator.SetBool(_isVictoryHash, _isVictory);
            }
            SyncStandUpSpeedParameter();
            SyncMantleSpeedParameter();
        }

        private void CacheAnimatorParams()
        {
            _speedHash = Animator.StringToHash(speedParam);
            _groundedHash = Animator.StringToHash(isGroundedParam);
            _vertVelHash = Animator.StringToHash(verticalVelocityParam);
            _isWalkingHash = Animator.StringToHash(isWalkingBoolParam);
            _jumpTrigHash = Animator.StringToHash(jumpTriggerParam);
            _hardLandTrigHash = Animator.StringToHash(hardLandTriggerParam);
            _isHardLandingHash = Animator.StringToHash(isHardLandingBoolParam);
            _standUpSpeedHash = Animator.StringToHash(standUpSpeedFloatParam);
            _isMantlingHash = Animator.StringToHash(isMantlingBoolParam);
            _mantleTrigHash = Animator.StringToHash(mantleTriggerParam);
            _mantleSpeedHash = Animator.StringToHash(mantleSpeedFloatParam);
            _nextIdleTrigHash = Animator.StringToHash(nextIdleTriggerParam);
            _goalReachedTrigHash = Animator.StringToHash(goalReachedTriggerParam);
            _isVictoryHash = Animator.StringToHash(isVictoryBoolParam);

            _hasSpeedParam = false;
            _hasGroundedParam = false;
            _hasVertVelParam = false;
            _hasIsWalkingParam = false;
            _hasJumpTrigger = false;
            _hasHardLandTrigger = false;
            _hasIsHardLandingParam = false;
            _hasStandUpSpeedParam = false;
            _hasIsMantlingParam = false;
            _hasMantleTrigger = false;
            _hasMantleSpeedParam = false;
            _hasNextIdleTrigger = false;
            _hasGoalReachedTrigger = false;
            _hasIsVictoryParam = false;

            if (targetAnimator == null || targetAnimator.runtimeAnimatorController == null)
                return;

            foreach (AnimatorControllerParameter p in targetAnimator.parameters)
            {
                if (p.nameHash == _speedHash && p.type == AnimatorControllerParameterType.Float) _hasSpeedParam = true;
                else if (p.nameHash == _groundedHash && p.type == AnimatorControllerParameterType.Bool) _hasGroundedParam = true;
                else if (p.nameHash == _vertVelHash && p.type == AnimatorControllerParameterType.Float) _hasVertVelParam = true;
                else if (p.nameHash == _isWalkingHash && p.type == AnimatorControllerParameterType.Bool) _hasIsWalkingParam = true;
                else if (p.nameHash == _jumpTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasJumpTrigger = true;
                else if (p.nameHash == _hardLandTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasHardLandTrigger = true;
                else if (p.nameHash == _isHardLandingHash && p.type == AnimatorControllerParameterType.Bool) _hasIsHardLandingParam = true;
                else if (p.nameHash == _standUpSpeedHash && p.type == AnimatorControllerParameterType.Float) _hasStandUpSpeedParam = true;
                else if (p.nameHash == _isMantlingHash && p.type == AnimatorControllerParameterType.Bool) _hasIsMantlingParam = true;
                else if (p.nameHash == _mantleTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasMantleTrigger = true;
                else if (p.nameHash == _mantleSpeedHash && p.type == AnimatorControllerParameterType.Float) _hasMantleSpeedParam = true;
                else if (p.nameHash == _nextIdleTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasNextIdleTrigger = true;
                else if (p.nameHash == _goalReachedTrigHash && p.type == AnimatorControllerParameterType.Trigger) _hasGoalReachedTrigger = true;
                else if (p.nameHash == _isVictoryHash && p.type == AnimatorControllerParameterType.Bool) _hasIsVictoryParam = true;
            }
        }

        private void BindInputActions()
        {
#if ENABLE_INPUT_SYSTEM
            if (inputActions == null) return;
            InputActionMap map = inputActions.FindActionMap(actionMapName, throwIfNotFound: false);
            if (map == null) return;

            _moveAction = map.FindAction("Move", throwIfNotFound: false);
            _jumpAction = map.FindAction("Jump", throwIfNotFound: false);
            _sprintAction = map.FindAction("Sprint", throwIfNotFound: false);
#endif
        }

        private Vector2 ReadMoveInput()
        {
#if ENABLE_INPUT_SYSTEM
            if (_moveAction != null)
            {
                Vector2 val = _moveAction.ReadValue<Vector2>();
                if (val.sqrMagnitude > 0.0001f) return val;
            }

            Keyboard kb = Keyboard.current;
            if (kb == null) return Vector2.zero;

            float x = 0f;
            float y = 0f;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) x -= 1f;
            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) x += 1f;
            if (kb.sKey.isPressed || kb.downArrowKey.isPressed) y -= 1f;
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed) y += 1f;
            return new Vector2(x, y);
#else
            return new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
#endif
        }

        private bool ReadJumpPressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (_jumpAction != null && _jumpAction.WasPressedThisFrame())
                return true;
            return Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
#else
            return Input.GetButtonDown("Jump");
#endif
        }

        private bool ReadJumpHeld()
        {
#if ENABLE_INPUT_SYSTEM
            if (_jumpAction != null && _jumpAction.IsPressed())
                return true;
            return Keyboard.current != null && Keyboard.current.spaceKey.isPressed;
#else
            return Input.GetButton("Jump");
#endif
        }

        private bool ReadSprintHeld()
        {
#if ENABLE_INPUT_SYSTEM
            if (_sprintAction != null && _sprintAction.IsPressed())
                return true;
            return Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed;
#else
            return Input.GetKey(KeyCode.LeftShift);
#endif
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = _isGrounded ? new Color(0.2f, 1f, 0.3f, 0.7f) : new Color(1f, 0.3f, 0.2f, 0.7f);
            float skin = _cc != null ? _cc.skinWidth : 0.08f;
            Vector3 sphereCenter = transform.position + Vector3.up * (groundCheckRadius - (groundCheckOffset + skin));
            Gizmos.DrawWireSphere(sphereCenter, groundCheckRadius);

            if (!enableLedgeMantle)
                return;

            float minH = Mathf.Max(0.2f, mantleMinHeight);
            float maxH = Mathf.Max(minH + 0.1f, mantleMaxHeight);
            Vector3 fwd = transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 minStart = transform.position + Vector3.up * minH;
            Vector3 maxStart = transform.position + Vector3.up * maxH;
            Vector3 minWall = minStart + fwd * mantleCheckDistance;
            Vector3 maxWall = maxStart + fwd * mantleCheckDistance;

            // Forward detection rays at min & max ledge height
            Gizmos.color = new Color(0.1f, 0.85f, 1f, 0.9f);
            Gizmos.DrawLine(minStart, minWall);
            Gizmos.DrawLine(maxStart, maxWall);

            // Catchable ledge height range bar
            Gizmos.color = new Color(1f, 0.9f, 0.15f, 0.9f);
            Gizmos.DrawLine(minWall, maxWall);

            // Inward top-surface downward probe reference
            Vector3 topProbeTop = maxWall + fwd * mantleForwardOffset + Vector3.up * 0.25f;
            Vector3 topProbeBot = minWall + fwd * mantleForwardOffset;
            Gizmos.color = new Color(0.2f, 1f, 0.45f, 0.85f);
            Gizmos.DrawLine(topProbeTop, topProbeBot);
            Gizmos.DrawWireSphere(topProbeBot, 0.05f);
        }
    }
}
