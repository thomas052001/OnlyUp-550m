using System.Text;
using UnityEditor;
using UnityEngine;

namespace OnlyUp.EditorTools
{
    public static class TrapPlatformGenerator
    {
        private const string PrefabRootDir = "Assets/Prefabs/TrapPlatforms";
        private const string MaterialDir   = "Assets/Prefabs/TrapPlatforms/Materials";

        private const string DeckMatPath    = MaterialDir + "/Mat_TrapPlatform_Deck.mat";
        private const string HazardMatPath  = MaterialDir + "/Mat_TrapPlatform_Hazard.mat";
        private const string SafePadMatPath = MaterialDir + "/Mat_TrapPlatform_SafePad.mat";

        private static readonly int BaseColorId  = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId      = Shader.PropertyToID("_Color");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        private static readonly int MetallicId   = Shader.PropertyToID("_Metallic");

        [MenuItem("Tools/LevelDesign/Generate Trap Platforms")]
        public static void GenerateTrapPlatforms()
        {
            EnsureFolderHierarchy(PrefabRootDir);
            EnsureFolderHierarchy(MaterialDir);

            var report = new StringBuilder();
            report.AppendLine("[TrapPlatformGenerator] 陷阱模組化平台生成完成：");

            Material deckMat = GetOrCreateMaterial(
                DeckMatPath,
                new Color(0.55f, 0.57f, 0.60f, 1f),
                metallic: 0.05f,
                smoothness: 0.25f,
                report);

            Material hazardMat = GetOrCreateMaterial(
                HazardMatPath,
                new Color(0.22f, 0.24f, 0.27f, 1f),
                metallic: 0.15f,
                smoothness: 0.35f,
                report);

            Material safePadMat = GetOrCreateMaterial(
                SafePadMatPath,
                new Color(0.13f, 0.34f, 0.44f, 1f),
                metallic: 0.10f,
                smoothness: 0.35f,
                report);

            CreateFlatBoxPrefab(
                "TrapDeck_Flat_10x10",
                new Vector3(10f, 0.5f, 10f),
                deckMat,
                report);

            CreateFlatBoxPrefab(
                "TrapBridge_Wide_4x16",
                new Vector3(4f, 0.5f, 16f),
                hazardMat,
                report);

            CreateFlatBoxPrefab(
                "TrapBeam_Narrow_1.5x12",
                new Vector3(1.5f, 0.5f, 12f),
                hazardMat,
                report);

            CreateRampPrefab(
                "TrapRamp_LogSlope_5x16",
                new Vector3(5f, 0.5f, 16f),
                slopeAngleX: -15f,
                hazardMat,
                report);

            CreateFlatBoxPrefab(
                "Checkpoint_SafePad_6x6",
                new Vector3(6f, 0.5f, 6f),
                safePadMat,
                report);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log(report.ToString());
        }

        private static void EnsureFolderHierarchy(string unityFolderPath)
        {
            string normalized = unityFolderPath.Replace("\\", "/").TrimEnd('/');
            if (AssetDatabase.IsValidFolder(normalized))
            {
                return;
            }

            string[] segments = normalized.Split('/');
            string current = segments[0];
            for (int i = 1; i < segments.Length; i++)
            {
                string next = $"{current}/{segments[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, segments[i]);
                }
                current = next;
            }
        }

        private static Material GetOrCreateMaterial(
            string assetPath,
            Color baseColor,
            float metallic,
            float smoothness,
            StringBuilder report)
        {
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (existing != null)
            {
                report.AppendLine($"  • [材質沿用] {assetPath}");
                return existing;
            }

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material mat = new Material(shader);

            if (mat.HasProperty(BaseColorId))  mat.SetColor(BaseColorId, baseColor);
            if (mat.HasProperty(ColorId))      mat.SetColor(ColorId, baseColor);
            if (mat.HasProperty(MetallicId))   mat.SetFloat(MetallicId, metallic);
            if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, smoothness);

            AssetDatabase.CreateAsset(mat, assetPath);
            report.AppendLine($"  • [材質新建] {assetPath} (Shader: {shader.name})");
            return mat;
        }

        private static void CreateFlatBoxPrefab(
            string prefabName,
            Vector3 size,
            Material material,
            StringBuilder report)
        {
            GameObject tempRoot = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                tempRoot.name = prefabName;
                tempRoot.transform.position = Vector3.zero;
                tempRoot.transform.rotation = Quaternion.identity;
                tempRoot.transform.localScale = size;

                ConfigurePlatformObject(tempRoot, material);

                string prefabPath = $"{PrefabRootDir}/{prefabName}.prefab";
                PrefabUtility.SaveAsPrefabAsset(tempRoot, prefabPath);
                report.AppendLine($"  • [Prefab] {prefabPath} ({size.x} x {size.y} x {size.z}, Layer=Default, BoxCollider)");
            }
            finally
            {
                Object.DestroyImmediate(tempRoot);
            }
        }

        private static void CreateRampPrefab(
            string prefabName,
            Vector3 slopeSize,
            float slopeAngleX,
            Material material,
            StringBuilder report)
        {
            GameObject tempRoot = new GameObject(prefabName);
            try
            {
                tempRoot.transform.position = Vector3.zero;
                tempRoot.transform.rotation = Quaternion.identity;
                tempRoot.transform.localScale = Vector3.one;
                tempRoot.layer = 0; // Default

                GameObject slopeChild = GameObject.CreatePrimitive(PrimitiveType.Cube);
                slopeChild.name = "SlopeSurface";
                slopeChild.transform.SetParent(tempRoot.transform, false);
                slopeChild.transform.localPosition = Vector3.zero;
                slopeChild.transform.localRotation = Quaternion.Euler(slopeAngleX, 0f, 0f);
                slopeChild.transform.localScale = slopeSize;

                ConfigurePlatformObject(slopeChild, material);

                string prefabPath = $"{PrefabRootDir}/{prefabName}.prefab";
                PrefabUtility.SaveAsPrefabAsset(tempRoot, prefabPath);
                report.AppendLine($"  • [Prefab] {prefabPath} (空父物件 + 子斜坡 {slopeSize.x} x {slopeSize.y} x {slopeSize.z}, X={slopeAngleX}°, Layer=Default, BoxCollider)");
            }
            finally
            {
                Object.DestroyImmediate(tempRoot);
            }
        }

        private static void ConfigurePlatformObject(GameObject go, Material material)
        {
            go.layer = 0; // Default

            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null && material != null)
            {
                renderer.sharedMaterial = material;
            }

            BoxCollider box = go.GetComponent<BoxCollider>();
            if (box == null)
            {
                box = go.AddComponent<BoxCollider>();
            }
            box.isTrigger = false;
            box.center = Vector3.zero;
            box.size = Vector3.one;
        }
    }
}
