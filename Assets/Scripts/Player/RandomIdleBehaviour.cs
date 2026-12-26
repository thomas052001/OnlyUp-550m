using UnityEngine;

namespace ParkourTraps.Player
{
    /// <summary>
    /// Lightweight StateMachineBehaviour for random in-place Idle rotation.
    /// - Idle state mode (isIdleState = true): waits a random [minSwitchSeconds, maxSwitchSeconds] while grounded,
    ///   stationary (Speed &lt; 0.1), not transitioning, and not hard-landing, then picks a new IdleIndex and fires NextIdle.
    /// - Lottery mode (isIdleState = false): attached to Locomotion / Fall / Stand Up so entering them rolls a fresh
    ///   IdleIndex (0..idleCount-1) for the next time the player stops or lands.
    /// </summary>
    public class RandomIdleBehaviour : StateMachineBehaviour
    {
        [Header("Mode")]
        [Tooltip("True on Idle states (times and triggers NextIdle). False on Locomotion / Fall / Stand Up (rolls IdleIndex on enter).")]
        public bool isIdleState = true;

        [Header("Random Idle Settings")]
        [Tooltip("Total number of Idle states (0 = Ymca Dance, 1..N-1 = additional Idle states).")]
        [Min(1)]
        public int idleCount = 3;

        [Tooltip("Minimum seconds to stay in this Idle before switching to another Idle.")]
        [Min(0.5f)]
        public float minSwitchSeconds = 4.0f;

        [Tooltip("Maximum seconds to stay in this Idle before switching to another Idle.")]
        [Min(0.5f)]
        public float maxSwitchSeconds = 8.0f;

        [Tooltip("Prevent selecting the exact same Idle twice in a row when idleCount > 1.")]
        public bool preventImmediateRepeat = true;

        private const string IdleIndexParam = "IdleIndex";
        private const string NextIdleParam = "NextIdle";
        private const string SpeedParam = "Speed";
        private const string IsGroundedParam = "IsGrounded";
        private const string IsHardLandingParam = "IsHardLanding";
        private const string IsMantlingParam = "IsMantling";
        private const string IsVictoryParam = "IsVictory";
        private const string IsRagdollGettingUpParam = "IsRagdollGettingUp";

        private float _timer;
        private float _targetDuration;

        private int _cachedAnimatorId;
        private int _idleIndexHash;
        private int _nextIdleHash;
        private int _speedHash;
        private int _isGroundedHash;
        private int _isHardLandingHash;
        private int _isMantlingHash;
        private int _isVictoryHash;
        private int _isRagdollGettingUpHash;

        private bool _hasIdleIndex;
        private bool _hasNextIdle;
        private bool _hasSpeed;
        private bool _hasIsGrounded;
        private bool _hasIsHardLanding;
        private bool _hasIsMantling;
        private bool _hasIsVictory;
        private bool _hasIsRagdollGettingUp;

        public override void OnStateEnter(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            if (animator == null) return;
            EnsureParamsCached(animator);

            if (isIdleState)
            {
                _timer = 0f;
                _targetDuration = RollSwitchDuration();
                if (_hasNextIdle)
                {
                    animator.ResetTrigger(_nextIdleHash);
                }
            }
            else
            {
                if (_hasNextIdle)
                {
                    animator.ResetTrigger(_nextIdleHash);
                }

                if (_hasIdleIndex && idleCount > 0)
                {
                    int rolled = idleCount > 1 ? Random.Range(0, idleCount) : 0;
                    animator.SetInteger(_idleIndexHash, rolled);
                }
            }
        }

        public override void OnStateUpdate(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            if (!isIdleState || animator == null || idleCount <= 1)
                return;

            EnsureParamsCached(animator);

            if (animator.IsInTransition(layerIndex))
                return;

            if (_hasSpeed && animator.GetFloat(_speedHash) >= 0.1f)
                return;

            if (_hasIsGrounded && !animator.GetBool(_isGroundedHash))
                return;

            if (_hasIsHardLanding && animator.GetBool(_isHardLandingHash))
                return;

            if (_hasIsMantling && animator.GetBool(_isMantlingHash))
                return;

            if (_hasIsVictory && animator.GetBool(_isVictoryHash))
                return;

            if (_hasIsRagdollGettingUp && animator.GetBool(_isRagdollGettingUpHash))
                return;

            _timer += Time.deltaTime;
            if (_timer < _targetDuration)
                return;

            int current = _hasIdleIndex
                ? Mathf.Clamp(animator.GetInteger(_idleIndexHash), 0, idleCount - 1)
                : 0;

            int nextIndex = (preventImmediateRepeat && idleCount > 1)
                ? (current + Random.Range(1, idleCount)) % idleCount
                : Random.Range(0, idleCount);

            if (_hasIdleIndex)
            {
                animator.SetInteger(_idleIndexHash, nextIndex);
            }

            if (_hasNextIdle)
            {
                animator.SetTrigger(_nextIdleHash);
            }

            _timer = 0f;
            _targetDuration = RollSwitchDuration();
        }

        public override void OnStateExit(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            if (animator == null) return;
            EnsureParamsCached(animator);

            if (_hasNextIdle)
            {
                animator.ResetTrigger(_nextIdleHash);
            }
        }

        private float RollSwitchDuration()
        {
            float minSec = Mathf.Max(0.1f, minSwitchSeconds);
            float maxSec = Mathf.Max(minSec, maxSwitchSeconds);
            return Random.Range(minSec, maxSec);
        }

        private void EnsureParamsCached(Animator animator)
        {
            int instanceId = animator.GetInstanceID();
            if (_cachedAnimatorId == instanceId)
                return;

            _cachedAnimatorId = instanceId;
            _idleIndexHash = Animator.StringToHash(IdleIndexParam);
            _nextIdleHash = Animator.StringToHash(NextIdleParam);
            _speedHash = Animator.StringToHash(SpeedParam);
            _isGroundedHash = Animator.StringToHash(IsGroundedParam);
            _isHardLandingHash = Animator.StringToHash(IsHardLandingParam);
            _isMantlingHash = Animator.StringToHash(IsMantlingParam);
            _isVictoryHash = Animator.StringToHash(IsVictoryParam);
            _isRagdollGettingUpHash = Animator.StringToHash(IsRagdollGettingUpParam);

            _hasIdleIndex = false;
            _hasNextIdle = false;
            _hasSpeed = false;
            _hasIsGrounded = false;
            _hasIsHardLanding = false;
            _hasIsMantling = false;
            _hasIsVictory = false;
            _hasIsRagdollGettingUp = false;

            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.nameHash == _idleIndexHash && p.type == AnimatorControllerParameterType.Int)
                    _hasIdleIndex = true;
                else if (p.nameHash == _nextIdleHash && p.type == AnimatorControllerParameterType.Trigger)
                    _hasNextIdle = true;
                else if (p.nameHash == _speedHash && p.type == AnimatorControllerParameterType.Float)
                    _hasSpeed = true;
                else if (p.nameHash == _isGroundedHash && p.type == AnimatorControllerParameterType.Bool)
                    _hasIsGrounded = true;
                else if (p.nameHash == _isHardLandingHash && p.type == AnimatorControllerParameterType.Bool)
                    _hasIsHardLanding = true;
                else if (p.nameHash == _isMantlingHash && p.type == AnimatorControllerParameterType.Bool)
                    _hasIsMantling = true;
                else if (p.nameHash == _isVictoryHash && p.type == AnimatorControllerParameterType.Bool)
                    _hasIsVictory = true;
                else if (p.nameHash == _isRagdollGettingUpHash && p.type == AnimatorControllerParameterType.Bool)
                    _hasIsRagdollGettingUp = true;
            }
        }
    }
}
