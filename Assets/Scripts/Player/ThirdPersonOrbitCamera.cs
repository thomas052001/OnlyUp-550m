using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace OnlyUp
{
    public class ThirdPersonOrbitCamera : MonoBehaviour
    {
        [Header("Target")]
        public Transform target;
        public Vector3 targetOffset = new Vector3(0f, 1.45f, 0f);

        [Header("Orbit Settings")]
        public float mouseSensitivity = 0.18f;
        public float minPitch = -45f;
        public float maxPitch = 75f;
        public float distance = 5.2f;
        public float minDistance = 2.4f;
        public float maxDistance = 9.5f;
        public float zoomSpeed = 0.6f;

        [Header("Collision & Smoothing")]
        public float followSmooth = 18f;
        public float collisionRadius = 0.28f;
        public LayerMask collisionMask = ~0;

        private float _yaw;
        private float _pitch = 16f;
        private Vector3 _smoothedPivot;
        private bool _cursorLocked = true;
        private bool _inputLocked;
        private float _savedGameplayDistance = -1f;
        private float _savedGameplayPitch = 16f;

        /// <summary>
        /// 當外部介面（如開始畫面／通關結算畫面）開啟時設為 true，鎖定視角旋轉並解鎖滑鼠游標。
        /// </summary>
        public bool InputLocked
        {
            get => _inputLocked;
            set
            {
                _inputLocked = value;
                if (_inputLocked)
                {
                    SetCursorLock(false);
                }
            }
        }

        private void Start()
        {
            if (target == null)
            {
                var player = FindFirstObjectByType<OnlyUpPlayerController>();
                if (player != null) target = player.transform;
            }

            if (target != null)
            {
                _yaw = target.eulerAngles.y;
                _smoothedPivot = target.position + targetOffset;
            }

            if (_savedGameplayDistance <= 0f)
            {
                _savedGameplayDistance = distance;
                _savedGameplayPitch = _pitch;
            }

            // 若場景存在 GameFlowManager 且目前處於 StartScreen / Finished，維持解鎖滑鼠
            if (_inputLocked || !GameFlowManager.AllowGameplayHotkeys)
            {
                SetCursorLock(false);
            }
            else
            {
                SetCursorLock(true);
            }
        }

        private void LateUpdate()
        {
            if (target == null) return;

            var kb = Keyboard.current;
            var mouse = Mouse.current;

            if (!_inputLocked)
            {
                if (kb != null && kb.escapeKey.wasPressedThisFrame)
                {
                    SetCursorLock(!_cursorLocked);
                }

                bool pointerOverUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
                if (!_cursorLocked && !pointerOverUi && mouse != null && mouse.leftButton.wasPressedThisFrame)
                {
                    SetCursorLock(true);
                }

                if (_cursorLocked && mouse != null)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    _yaw += delta.x * mouseSensitivity;
                    _pitch = Mathf.Clamp(_pitch - delta.y * mouseSensitivity, minPitch, maxPitch);

                    float scroll = mouse.scroll.ReadValue().y;
                    if (Mathf.Abs(scroll) > 0.01f)
                    {
                        distance = Mathf.Clamp(distance - Mathf.Sign(scroll) * zoomSpeed, minDistance, maxDistance);
                    }
                }

                var pad = Gamepad.current;
                if (pad != null)
                {
                    Vector2 look = pad.rightStick.ReadValue();
                    if (look.sqrMagnitude > 0.02f)
                    {
                        _yaw += look.x * 140f * Time.deltaTime;
                        _pitch = Mathf.Clamp(_pitch - look.y * 110f * Time.deltaTime, minPitch, maxPitch);
                    }
                }
            }

            Vector3 desiredPivot = target.position + targetOffset;
            _smoothedPivot = Vector3.Lerp(_smoothedPivot, desiredPivot, 1f - Mathf.Exp(-followSmooth * Time.deltaTime));

            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 backDir = rot * Vector3.back;
            float actualDist = distance;

            if (Physics.SphereCast(_smoothedPivot, collisionRadius, backDir, out RaycastHit hit, distance, collisionMask, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(target))
                {
                    actualDist = Mathf.Max(0.7f, hit.distance - 0.1f);
                }
            }

            transform.position = _smoothedPivot + backDir * actualDist;
            transform.rotation = rot;
        }

        public void SetGameplayCursorLock(bool locked)
        {
            SetCursorLock(locked);
        }

        /// <summary>
        /// 開始／結束畫面時將相機定格於能同時看到角色、起點廣場與向上延伸高塔的視角。
        /// </summary>
        public void ApplyMenuFraming(float yaw, float pitch, float customDistance, bool snapImmediately = true)
        {
            if (_savedGameplayDistance <= 0f)
            {
                _savedGameplayDistance = distance;
                _savedGameplayPitch = _pitch;
            }

            _yaw = yaw;
            _pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(customDistance, minDistance, maxDistance);

            if (snapImmediately && target != null)
            {
                _smoothedPivot = target.position + targetOffset;
            }
        }

        public void RestoreGameplayFraming(float? resetYaw = null)
        {
            if (_savedGameplayDistance > 0f)
            {
                distance = _savedGameplayDistance;
                _pitch = _savedGameplayPitch;
            }
            if (resetYaw.HasValue)
            {
                _yaw = resetYaw.Value;
            }
            if (target != null)
            {
                _smoothedPivot = target.position + targetOffset;
            }
        }

        private void SetCursorLock(bool locked)
        {
            _cursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}
