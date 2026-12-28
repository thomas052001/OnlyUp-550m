using System;
using System.Collections.Generic;
using UnityEngine;

namespace OnlyUp
{
    public class HeightChunkStreamer : MonoBehaviour
    {
        [Serializable]
        public struct ChunkEntry
        {
            public GameObject root;
            public float minY;
            public float maxY;
            public bool alwaysActive;
        }

        [Header("References")]
        public Transform player;

        [Header("Streaming Window (Meters)")]
        public float keepActiveBelow = 260f;
        public float keepActiveAbove = 300f;
        public float updateInterval = 0.25f;

        public List<ChunkEntry> chunks = new List<ChunkEntry>();

        private float _timer;

        private void Start()
        {
            if (player == null)
            {
                var respawn = FindFirstObjectByType<PlayerRespawnHandler>();
                if (respawn != null)
                {
                    player = respawn.transform;
                }
                else
                {
                    var pc = FindFirstObjectByType<OnlyUpPlayerController>();
                    if (pc != null) player = pc.transform;
                }
            }
            RefreshChunks();
        }

        private void Update()
        {
            _timer += Time.deltaTime;
            if (_timer >= updateInterval)
            {
                _timer = 0f;
                RefreshChunks();
            }
        }

        public void RefreshChunks()
        {
            if (player == null || chunks == null || chunks.Count == 0) return;
            RefreshChunksForAltitude(player.position.y);
        }

        public void RefreshChunksForAltitude(float altitudeY)
        {
            if (chunks == null || chunks.Count == 0) return;

            float lowBound = altitudeY - keepActiveBelow;
            float highBound = altitudeY + keepActiveAbove;

            for (int i = 0; i < chunks.Count; i++)
            {
                ChunkEntry c = chunks[i];
                if (c.root == null) continue;

                bool shouldBeActive = c.alwaysActive || (c.maxY >= lowBound && c.minY <= highBound);
                if (c.root.activeSelf != shouldBeActive)
                {
                    c.root.SetActive(shouldBeActive);
                }
            }
        }
    }
}
