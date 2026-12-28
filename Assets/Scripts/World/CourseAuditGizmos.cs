using System;
using System.Collections.Generic;
using UnityEngine;

namespace OnlyUp
{
    /// <summary>
    /// 在 Scene 視窗繪製關卡健檢輔助線（Gizmos）：
    /// - 綠色：輕鬆跳過
    /// - 黃色：極限跳躍（接近安全距離／高度上限）
    /// - 紅色：跳不過去（超過安全極限）
    /// - 洋紅色方塊：孤立浮空或過度傾斜的異常平台標記
    /// 由選單 Tools/LevelDesign/Audit And Fix Course 自動更新資料。
    /// </summary>
    [ExecuteAlways]
    public class CourseAuditGizmos : MonoBehaviour
    {
        public enum JumpSeverity
        {
            Easy = 0,
            Tight = 1,
            Unjumpable = 2
        }

        [Serializable]
        public struct JumpLinkData
        {
            public string fromName;
            public string toName;
            public Vector3 startPoint;
            public Vector3 endPoint;
            public float horizontalDistance;
            public float verticalDelta;
            public JumpSeverity severity;
            public bool isAutoBridgeLink;
        }

        [Serializable]
        public struct IssueMarkerData
        {
            public string label;
            public Vector3 position;
            public float radius;
            public bool isFixed;
        }

        [Header("Scene 視窗輔助線顯示設定")]
        public bool showGizmos = true;
        public bool showEasyLinks = true;
        public bool showTightLinks = true;
        public bool showUnjumpableLinks = true;
        public bool showIssueMarkers = true;
        public bool showLabelsForWarnings = true;

        [Tooltip("距離 Scene 相機多少公尺內才顯示文字標籤（避免畫面雜亂）。")]
        [Min(5f)]
        public float labelMaxCameraDistance = 55f;

        [Header("健檢統計（唯讀參考）")]
        public float computedSafeMaxHorizontal = 4.8f;
        public float computedSafeMaxVertical = 1.95f;
        public int totalLinks;
        public int easyLinkCount;
        public int tightLinkCount;
        public int unjumpableLinkCount;
        public int autoBridgesCreated;

        [HideInInspector]
        public List<JumpLinkData> links = new List<JumpLinkData>();

        [HideInInspector]
        public List<IssueMarkerData> issueMarkers = new List<IssueMarkerData>();

        public void ClearData()
        {
            links.Clear();
            issueMarkers.Clear();
            totalLinks = 0;
            easyLinkCount = 0;
            tightLinkCount = 0;
            unjumpableLinkCount = 0;
            autoBridgesCreated = 0;
        }

        private void OnDrawGizmos()
        {
            if (!showGizmos)
            {
                return;
            }

            if (links != null)
            {
                for (int i = 0; i < links.Count; i++)
                {
                    JumpLinkData link = links[i];
                    if (link.severity == JumpSeverity.Easy && !showEasyLinks) continue;
                    if (link.severity == JumpSeverity.Tight && !showTightLinks) continue;
                    if (link.severity == JumpSeverity.Unjumpable && !showUnjumpableLinks) continue;

                    Color c = GetSeverityColor(link.severity);
                    Gizmos.color = c;

                    // 繪製略帶弧度的跳躍連線，讓高度差與落點更一目了然
                    Vector3 mid = (link.startPoint + link.endPoint) * 0.5f;
                    float arcLift = Mathf.Clamp(link.horizontalDistance * 0.14f, 0.25f, 1.25f);
                    mid.y = Mathf.Max(link.startPoint.y, link.endPoint.y) + arcLift;

                    DrawArc(link.startPoint, mid, link.endPoint, 10);
                    Gizmos.DrawSphere(link.startPoint, link.severity == JumpSeverity.Unjumpable ? 0.28f : 0.16f);
                    Gizmos.DrawSphere(link.endPoint, link.severity == JumpSeverity.Unjumpable ? 0.28f : 0.16f);

#if UNITY_EDITOR
                    if (showLabelsForWarnings &&
                        (link.severity != JumpSeverity.Easy || link.isAutoBridgeLink))
                    {
                        DrawSceneLabelIfNear(
                            mid + Vector3.up * 0.35f,
                            FormatLinkLabel(link),
                            c);
                    }
#endif
                }
            }

            if (showIssueMarkers && issueMarkers != null)
            {
                for (int i = 0; i < issueMarkers.Count; i++)
                {
                    IssueMarkerData marker = issueMarkers[i];
                    Color c = marker.isFixed
                        ? new Color(0.25f, 0.88f, 1.0f, 0.9f)
                        : new Color(1.0f, 0.25f, 0.85f, 0.95f);

                    Gizmos.color = c;
                    float r = Mathf.Max(0.4f, marker.radius);
                    Gizmos.DrawWireCube(marker.position, Vector3.one * (r * 1.4f));

#if UNITY_EDITOR
                    if (showLabelsForWarnings)
                    {
                        DrawSceneLabelIfNear(marker.position + Vector3.up * (r + 0.4f), marker.label, c);
                    }
#endif
                }
            }
        }

        private static void DrawArc(Vector3 p0, Vector3 p1, Vector3 p2, int segments)
        {
            Vector3 prev = p0;
            for (int i = 1; i <= segments; i++)
            {
                float t = i / (float)segments;
                float u = 1f - t;
                Vector3 pt = (u * u * p0) + (2f * u * t * p1) + (t * t * p2);
                Gizmos.DrawLine(prev, pt);
                prev = pt;
            }
        }

        private static Color GetSeverityColor(JumpSeverity severity)
        {
            switch (severity)
            {
                case JumpSeverity.Easy:
                    return new Color(0.18f, 0.92f, 0.36f, 0.88f);
                case JumpSeverity.Tight:
                    return new Color(1.0f, 0.84f, 0.12f, 0.95f);
                case JumpSeverity.Unjumpable:
                    return new Color(1.0f, 0.18f, 0.18f, 1.0f);
                default:
                    return Color.white;
            }
        }

        private static string FormatLinkLabel(JumpLinkData link)
        {
            string tag = link.severity == JumpSeverity.Unjumpable
                ? "[跳不過]"
                : (link.isAutoBridgeLink ? "[已微調]" : "[極限]");
            return $"{tag} H:{link.horizontalDistance:F1}m  dY:{link.verticalDelta:+0.0;-0.0;0.0}m";
        }

#if UNITY_EDITOR
        private void DrawSceneLabelIfNear(Vector3 worldPos, string text, Color color)
        {
            UnityEditor.SceneView sv = UnityEditor.SceneView.currentDrawingSceneView;
            if (sv == null || sv.camera == null) return;

            float dist = Vector3.Distance(sv.camera.transform.position, worldPos);
            if (dist > labelMaxCameraDistance) return;

            GUIStyle style = new GUIStyle(UnityEditor.EditorStyles.boldLabel);
            style.normal.textColor = color;
            style.fontSize = 11;
            UnityEditor.Handles.Label(worldPos, text, style);
        }
#endif
    }
}
