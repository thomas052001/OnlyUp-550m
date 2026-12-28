using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Buried Landmine trap (using repaired Mine-01).
    /// Root pivot sits on the ground (Y = 0) while visualRoot is sunk underground so only
    /// protrusionHeight (default 0.07m) pokes out. Supports configurable detonation delay (0 = instant),
    /// subtle red LED blink, area-of-effect explosion knockback, expanding URP-compatible shockwave VFX,
    /// AudioClip playback, and automatic re-arming.
    /// </summary>
    public class LandmineTrap : TrapBase
    {
        [Header("Burial Depth & Appearance")]
        [Tooltip("Height (meters) of the mine top exposed above Y = 0 ground. Default 0.07m (0.06~0.08m).")]
        [Range(0.02f, 0.25f)]
        [SerializeField] private float protrusionHeight = 0.07f;

        [Tooltip("Total unburied height (meters) of the scaled mine mesh.")]
        [SerializeField] private float totalVisualHeight = 0.21f;

        [Tooltip("Child transform holding the mine visual mesh + top LED.")]
        [SerializeField] private Transform visualRoot;

        [Tooltip("Renderer for the small red top indicator light.")]
        [SerializeField] private Renderer ledRenderer;

        [SerializeField] private Color ledIdleColor = new Color(1f, 0.1f, 0.05f, 1f);
        [SerializeField] private float idleBlinkSpeed = 2.5f;
        [SerializeField] private float armedBlinkSpeed = 16f;

        [Header("Detonation & Explosion")]
        [Tooltip("Delay in seconds before exploding after stepped on (0 = instant explosion).")]
        [Min(0f)]
        [SerializeField] private float detonationDelay = 0f;

        [Tooltip("Radius (meters) of the explosion knockback blast.")]
        [SerializeField] private float explosionRadius = 3.5f;

        [Tooltip("Maximum vertical height difference above the mine surface allowed to trigger detonation (lets jumping players clear the mine safely).")]
        [SerializeField] private float maxTriggerHeightOffset = 0.45f;

        [Tooltip("Optional explosion sound effect.")]
        [SerializeField] private AudioClip explosionClip;

        [SerializeField] private float explosionVolume = 0.85f;

        [Header("Explosion VFX")]
        [Tooltip("Explosion VFX prefab spawned at the mine's position on detonation.")]
        [SerializeField] private GameObject explosionVfxPrefab;

        [Tooltip("Lifetime (seconds) before the spawned explosion VFX instance is destroyed.")]
        [Min(0.1f)]
        [SerializeField] private float vfxLifetime = 2.5f;

        [Header("Shockwave VFX")]
        [Tooltip("Optional custom explosion VFX prefab. If empty, spawns a built-in URP expanding shockwave sphere + particles.")]
        [SerializeField] private GameObject customExplosionVfxPrefab;

        [Tooltip("Optional URP material used for the built-in expanding shockwave sphere.")]
        [SerializeField] private Material shockwaveMaterial;

        [Header("Auto Re-arm")]
        [SerializeField] private bool autoRearm = true;
        [SerializeField] private float rearmDelay = 4.0f;

        [Header("Landmine Events")]
        public UnityEvent onDetonated;
        public UnityEvent onRearmed;

        private enum MineState { Armed, TriggeredDelay, Detonated }
        private MineState _state = MineState.Armed;
        private Collider _triggerCollider;
        private MaterialPropertyBlock _ledPropBlock;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        public float ProtrusionHeight
        {
            get => protrusionHeight;
            set
            {
                protrusionHeight = Mathf.Clamp(value, 0.02f, 0.25f);
                ApplyBurialDepth();
            }
        }

        public void AssignMineSetup(Transform visual, Renderer led, float visualHeight, Material vfxMat)
        {
            visualRoot = visual;
            ledRenderer = led;
            totalVisualHeight = Mathf.Max(0.05f, visualHeight);
            shockwaveMaterial = vfxMat;
            ApplyBurialDepth();
        }

        private void OnValidate()
        {
            ApplyBurialDepth();
        }

        private void Awake()
        {
            _triggerCollider = GetComponentInChildren<Collider>();
            if (_triggerCollider is SphereCollider sphere)
            {
                explosionRadius = Mathf.Max(explosionRadius, sphere.radius * 2.5f);
            }
            else if (_triggerCollider is BoxCollider box)
            {
                float halfHoriz = Mathf.Max(box.size.x, box.size.z) * 0.5f;
                explosionRadius = Mathf.Max(explosionRadius, halfHoriz * 2.5f);
            }
            _ledPropBlock = new MaterialPropertyBlock();
            ApplyBurialDepth();
            SetMineVisualsVisible(true);
        }

        private void Update()
        {
            UpdateLedBlink();
        }

        public void ApplyBurialDepth()
        {
            if (visualRoot == null) return;
            // Mine mesh bottom is at local Y = 0 inside visualRoot and top is at totalVisualHeight.
            // Sink visualRoot so top sits at protrusionHeight above Root Y = 0.
            float sinkY = protrusionHeight - totalVisualHeight;
            Vector3 p = visualRoot.localPosition;
            visualRoot.localPosition = new Vector3(p.x, sinkY, p.z);
        }

        private void UpdateLedBlink()
        {
            if (ledRenderer == null || _state == MineState.Detonated)
                return;

            float speed = (_state == MineState.TriggeredDelay) ? armedBlinkSpeed : idleBlinkSpeed;
            float pulse = 0.25f + 0.75f * (0.5f + 0.5f * Mathf.Sin(Time.time * speed * Mathf.PI));
            Color c = ledIdleColor * (0.4f + pulse * 0.6f);
            Color emissive = ledIdleColor * (pulse * 3.5f);

            ledRenderer.GetPropertyBlock(_ledPropBlock);
            _ledPropBlock.SetColor(BaseColorId, c);
            _ledPropBlock.SetColor(EmissionColorId, emissive);
            ledRenderer.SetPropertyBlock(_ledPropBlock);
        }

        protected override bool IsTrapHazardActive() => _state == MineState.Armed;

        protected override void OnPlayerHit(GameObject playerObj, Collider hitCollider)
        {
            if (_state != MineState.Armed)
                return;

            // 高度差過濾（沿地雷法線方向計算，相容斜坡）：玩家起跳高於地雷 0.45m 以上時不引爆
            float heightAboveMine = Vector3.Dot(playerObj.transform.position - transform.position, transform.up);
            if (heightAboveMine >= maxTriggerHeightOffset)
                return;

            if (detonationDelay <= 0.001f)
            {
                Detonate();
            }
            else
            {
                _state = MineState.TriggeredDelay;
                if (enableDebugLog)
                {
                    Debug.Log($"[LandmineTrap] '{name}' triggered by '{playerObj.name}', detonating in {detonationDelay:F2}s!", this);
                }
                StartCoroutine(DelayedDetonateRoutine());
            }
        }

        private IEnumerator DelayedDetonateRoutine()
        {
            yield return new WaitForSeconds(detonationDelay);
            Detonate();
        }

        private void Detonate()
        {
            _state = MineState.Detonated;
            SetMineVisualsVisible(false);
            if (_triggerCollider != null) _triggerCollider.enabled = false;

            Vector3 blastCenter = transform.position + Vector3.up * 0.05f;

            // Play explosion sound if assigned
            if (explosionClip != null)
            {
                AudioSource.PlayClipAtPoint(explosionClip, blastCenter, explosionVolume);
            }

            // Spawn VFX
            SpawnExplosionVfx(blastCenter);

            // Apply area knockback to all unique players inside explosionRadius
            Collider[] hits = Physics.OverlapSphere(blastCenter, explosionRadius, ~0, QueryTriggerInteraction.Collide);
            HashSet<GameObject> affectedPlayers = new HashSet<GameObject>();

            for (int i = 0; i < hits.Length; i++)
            {
                GameObject playerObj = ResolvePlayerRoot(hits[i]);
                if (playerObj == null) continue;
                if (!affectedPlayers.Add(playerObj)) continue;

                Vector3 away = playerObj.transform.position - blastCenter;
                away.y = 0f;
                float dist = away.magnitude;
                // 提高遠端衰減下限（0.70）並混合「往後退方向」，確保踩到地雷總是往斜上方＋後方狠狠炸飛，不會誤把玩家往前炸過關
                float falloff = Mathf.Lerp(1f, 0.70f, Mathf.Clamp01(dist / Mathf.Max(0.1f, explosionRadius)));
                Vector3 playerBack = -playerObj.transform.forward;
                playerBack.y = 0f;
                if (playerBack.sqrMagnitude > 0.001f) playerBack.Normalize();

                Vector3 awayNorm = away.sqrMagnitude > 0.001f ? away.normalized : playerBack;
                Vector3 dir = (awayNorm * 0.55f + playerBack * 0.45f);
                if (dir.sqrMagnitude < 0.001f) dir = playerBack.sqrMagnitude > 0.001f ? playerBack : -transform.forward;
                dir.Normalize();

                ApplyStandardHitResponse(
                    playerObj,
                    dir,
                    horizontalKnockbackForce * falloff,
                    upwardKnockbackForce * falloff);
            }

            if (enableDebugLog)
            {
                Debug.Log($"[LandmineTrap] '{name}' DETONATED (radius={explosionRadius:F1}m, playersHit={affectedPlayers.Count}).", this);
            }

            onDetonated?.Invoke();

            if (autoRearm)
            {
                StartCoroutine(RearmRoutine());
            }
        }

        private IEnumerator RearmRoutine()
        {
            yield return new WaitForSeconds(rearmDelay);
            _state = MineState.Armed;
            SetMineVisualsVisible(true);
            if (_triggerCollider != null) _triggerCollider.enabled = true;
            if (enableDebugLog)
            {
                Debug.Log($"[LandmineTrap] '{name}' re-armed.", this);
            }
            onRearmed?.Invoke();
        }

        private void SetMineVisualsVisible(bool visible)
        {
            if (visualRoot != null)
            {
                visualRoot.gameObject.SetActive(visible);
            }
        }

        private void SpawnExplosionVfx(Vector3 center)
        {
            if (explosionVfxPrefab != null)
            {
                GameObject vfx = Instantiate(explosionVfxPrefab, transform.position, Quaternion.identity);
                ParticleSystem[] particleSystems = vfx.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < particleSystems.Length; i++)
                {
                    var vfxMain = particleSystems[i].main;
                    vfxMain.loop = false;
                }
                Destroy(vfx, vfxLifetime);
                return;
            }

            if (customExplosionVfxPrefab != null)
            {
                GameObject vfx = Instantiate(customExplosionVfxPrefab, center, Quaternion.identity);
                Destroy(vfx, 3f);
                return;
            }

            // Built-in URP-safe expanding shockwave sphere + simple burst particles
            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.name = "Landmine_Shockwave";
            sphere.transform.position = center;
            sphere.transform.localScale = Vector3.one * 0.2f;
            Destroy(sphere.GetComponent<Collider>());

            Renderer r = sphere.GetComponent<Renderer>();
            if (shockwaveMaterial != null)
            {
                r.sharedMaterial = shockwaveMaterial;
            }
            else
            {
                Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Universal Render Pipeline/Lit");
                if (urpUnlit != null)
                {
                    Material mat = new Material(urpUnlit);
                    mat.SetColor(BaseColorId, new Color(1f, 0.42f, 0.08f, 0.7f));
                    r.material = mat;
                }
            }

            StartCoroutine(AnimateShockwaveSphere(sphere, explosionRadius * 1.45f, 0.35f));

            // Simple burst particles using URP Unlit
            GameObject psObj = new GameObject("Landmine_BurstParticles");
            psObj.transform.position = center + Vector3.up * 0.1f;
            ParticleSystem ps = psObj.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.duration = 0.5f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.55f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 8.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.32f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.75f, 0.15f), new Color(1f, 0.25f, 0.05f));
            main.gravityModifier = 0.6f;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 24) });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Hemisphere;
            shape.radius = 0.25f;

            ParticleSystemRenderer psr = psObj.GetComponent<ParticleSystemRenderer>();
            Shader particleShader = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (particleShader != null)
            {
                Material pMat = new Material(particleShader);
                pMat.SetColor(BaseColorId, new Color(1f, 0.55f, 0.12f, 1f));
                psr.material = pMat;
            }

            ps.Play();
            Destroy(psObj, 1.2f);
        }

        private IEnumerator AnimateShockwaveSphere(GameObject sphere, float targetScale, float duration)
        {
            float t = 0f;
            Renderer rend = sphere.GetComponent<Renderer>();
            MaterialPropertyBlock mpb = new MaterialPropertyBlock();

            while (t < duration && sphere != null)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / duration);
                float eased = 1f - Mathf.Pow(1f - u, 3f);
                sphere.transform.localScale = Vector3.one * Mathf.Lerp(0.25f, targetScale, eased);

                if (rend != null)
                {
                    Color c = Color.Lerp(new Color(1f, 0.75f, 0.2f, 0.85f), new Color(1f, 0.15f, 0.02f, 0f), u);
                    rend.GetPropertyBlock(mpb);
                    mpb.SetColor(BaseColorId, c);
                    rend.SetPropertyBlock(mpb);
                }
                yield return null;
            }

            if (sphere != null) Destroy(sphere);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.25f, 0.1f, 0.45f);
            Gizmos.DrawWireSphere(transform.position, explosionRadius);
        }
    }
}
