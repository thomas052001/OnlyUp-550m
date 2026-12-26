using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace OnlyUp.EditorTools
{
    public static class ImportedUrpMaterialFixer
    {
        private static readonly string[] TargetPackFolders =
        {
            "Assets/TrafficControl_KurotatsuStudios",
            "Assets/Sector Warzone",
            "Assets/Sayantan",
            "Assets/ithappy",
            "Assets/(HDRP) NYC-Like City Buildings Set (PBR)"
        };

        private static readonly int BaseMapId           = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorId         = Shader.PropertyToID("_BaseColor");
        private static readonly int BumpMapId           = Shader.PropertyToID("_BumpMap");
        private static readonly int BumpScaleId         = Shader.PropertyToID("_BumpScale");
        private static readonly int MetallicGlossMapId  = Shader.PropertyToID("_MetallicGlossMap");
        private static readonly int MetallicId          = Shader.PropertyToID("_Metallic");
        private static readonly int SmoothnessId        = Shader.PropertyToID("_Smoothness");
        private static readonly int OcclusionMapId      = Shader.PropertyToID("_OcclusionMap");
        private static readonly int OcclusionStrengthId = Shader.PropertyToID("_OcclusionStrength");
        private static readonly int EmissionMapId       = Shader.PropertyToID("_EmissionMap");
        private static readonly int EmissionColorId     = Shader.PropertyToID("_EmissionColor");

        [MenuItem("Tools/LevelDesign/Fix Imported URP Materials")]
        public static void FixImportedUrpMaterials()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null)
            {
                Debug.LogError("[ImportedUrpMaterialFixer] 找不到 'Universal Render Pipeline/Lit' Shader，請確認專案已安裝 URP。");
                return;
            }

            // 收集預設匯入包資料夾，並自動偵測 Assets/ 下任何名稱含 HDRP 或 NYC 的資料夾
            var folderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < TargetPackFolders.Length; i++)
            {
                if (AssetDatabase.IsValidFolder(TargetPackFolders[i]))
                {
                    folderSet.Add(TargetPackFolders[i]);
                }
            }

            foreach (string sub in AssetDatabase.GetSubFolders("Assets"))
            {
                if (sub.IndexOf("HDRP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sub.IndexOf("NYC", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    folderSet.Add(sub);
                }
            }

            if (folderSet.Count == 0)
            {
                Debug.LogWarning("[ImportedUrpMaterialFixer] 找不到指定匯入素材包資料夾，未進行任何轉換。");
                return;
            }

            var existingFolders = new List<string>(folderSet);
            existingFolders.Sort(StringComparer.OrdinalIgnoreCase);

            int totalScanned = 0;
            int totalFixed = 0;
            int totalHdrpConverted = 0;
            int totalAlreadyUrp = 0;
            int totalSkippedSkybox = 0;
            var perPackFixed = new Dictionary<string, int>();

            for (int f = 0; f < existingFolders.Count; f++)
            {
                string folder = existingFolders[f];
                perPackFixed[folder] = 0;

                string[] matGuids = AssetDatabase.FindAssets("t:Material", new[] { folder });
                for (int i = 0; i < matGuids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(matGuids[i]);
                    Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (mat == null) continue;

                    totalScanned++;

                    string currentShaderName = mat.shader != null ? mat.shader.name : string.Empty;
                    if (currentShaderName.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                    {
                        totalAlreadyUrp++;
                        continue;
                    }

                    if (currentShaderName.StartsWith("Skybox/", StringComparison.Ordinal))
                    {
                        totalSkippedSkybox++;
                        continue;
                    }

                    bool looksLikeHdrp = currentShaderName.StartsWith("HDRP/", StringComparison.OrdinalIgnoreCase) ||
                                         HasSavedProperty(mat, "m_SavedProperties.m_TexEnvs", "_BaseColorMap") ||
                                         HasSavedProperty(mat, "m_SavedProperties.m_TexEnvs", "_NormalMap");

                    ConvertMaterialToUrpLit(mat, urpLit, looksLikeHdrp);
                    EditorUtility.SetDirty(mat);
                    totalFixed++;
                    perPackFixed[folder]++;
                    if (looksLikeHdrp) totalHdrpConverted++;
                }
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var report = new StringBuilder();
            report.AppendLine($"[ImportedUrpMaterialFixer] URP 材質修復完成！共修復 {totalFixed} 顆材質球（其中 HDRP 轉換：{totalHdrpConverted} 顆；總掃描 {totalScanned} 顆，原已為 URP：{totalAlreadyUrp} 顆，略過 Skybox：{totalSkippedSkybox} 顆）");
            foreach (var kv in perPackFixed)
            {
                report.AppendLine($"  • {kv.Key}：修復 {kv.Value} 顆");
            }
            Debug.Log(report.ToString());
        }

        private static void ConvertMaterialToUrpLit(Material mat, Shader urpLit, bool isHdrpSource)
        {
            // 1. 主貼圖優先順序：HDRP _BaseColorMap -> Legacy/Standard _MainTex -> _BaseMap
            Texture baseMap = TryGetTexture(mat, "_BaseColorMap", out Vector2 mapScale, out Vector2 mapOffset);
            if (baseMap == null) baseMap = TryGetTexture(mat, "_MainTex", out mapScale, out mapOffset);
            if (baseMap == null) baseMap = TryGetTexture(mat, "_BaseMap", out mapScale, out mapOffset);

            // 2. 主顏色優先順序：HDRP _BaseColor -> Legacy/Standard _Color
            Color baseColor = Color.white;
            if (!TryGetColor(mat, "_BaseColor", out baseColor))
            {
                TryGetColor(mat, "_Color", out baseColor);
            }

            // 3. 法線貼圖優先順序：HDRP _NormalMap -> Standard _BumpMap
            Texture normalMap = TryGetTexture(mat, "_NormalMap", out _, out _);
            if (normalMap == null) normalMap = TryGetTexture(mat, "_BumpMap", out _, out _);

            float bumpScale = TryGetFloat(mat, "_NormalScale", out bool hasNormalScale)
                ? ReadFloatFallback(mat, "_NormalScale", 1.0f)
                : ReadFloatFallback(mat, "_BumpScale", 1.0f);
            if (!hasNormalScale) bumpScale = ReadFloatFallback(mat, "_BumpScale", 1.0f);

            // 4. 金屬度／光滑度／遮蔽／自發光
            Texture metallicMap = TryGetTexture(mat, "_MetallicGlossMap", out _, out _);
            float metallic = ReadFloatFallback(mat, "_Metallic", 0.0f);
            float smoothness = mat.HasProperty("_Glossiness")
                ? mat.GetFloat("_Glossiness")
                : ReadFloatFallback(mat, "_Smoothness", isHdrpSource ? 0.25f : 0.25f);
            if (isHdrpSource && metallicMap == null)
            {
                // HDRP 建築材質無 MaskMap 轉換時適度收斂光滑度，避免磚牆／水泥過度反光
                smoothness = Mathf.Min(smoothness, 0.35f);
            }

            Texture occlusionMap = TryGetTexture(mat, "_OcclusionMap", out _, out _);
            float occlusionStrength = ReadFloatFallback(mat, "_OcclusionStrength", 1.0f);

            Texture emissionMap = TryGetTexture(mat, "_EmissiveColorMap", out _, out _);
            if (emissionMap == null) emissionMap = TryGetTexture(mat, "_EmissionMap", out _, out _);

            Color emissionColor = Color.black;
            bool hasEmissionColor = TryGetColor(mat, "_EmissiveColor", out emissionColor) ||
                                    TryGetColor(mat, "_EmissionColor", out emissionColor);
            bool wasEmissionEnabled = mat.IsKeywordEnabled("_EMISSION") ||
                                      emissionMap != null ||
                                      (hasEmissionColor && emissionColor.maxColorComponent > 0.01f);

            // 切換至 URP Lit 並寫回所有對應貼圖與參數
            mat.shader = urpLit;

            if (baseMap != null)
            {
                mat.SetTexture(BaseMapId, baseMap);
                mat.SetTextureScale(BaseMapId, mapScale);
                mat.SetTextureOffset(BaseMapId, mapOffset);
            }

            mat.SetColor(BaseColorId, baseColor);

            if (normalMap != null)
            {
                mat.SetTexture(BumpMapId, normalMap);
                mat.SetFloat(BumpScaleId, bumpScale);
                mat.EnableKeyword("_NORMALMAP");
            }
            else
            {
                mat.DisableKeyword("_NORMALMAP");
            }

            if (metallicMap != null)
            {
                mat.SetTexture(MetallicGlossMapId, metallicMap);
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            else
            {
                mat.DisableKeyword("_METALLICSPECGLOSSMAP");
            }

            mat.SetFloat(MetallicId, Mathf.Clamp01(metallic));
            mat.SetFloat(SmoothnessId, Mathf.Clamp01(smoothness));

            if (occlusionMap != null)
            {
                mat.SetTexture(OcclusionMapId, occlusionMap);
                mat.SetFloat(OcclusionStrengthId, occlusionStrength);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }

            if (wasEmissionEnabled)
            {
                if (emissionMap != null) mat.SetTexture(EmissionMapId, emissionMap);
                if (hasEmissionColor) mat.SetColor(EmissionColorId, emissionColor);
                mat.EnableKeyword("_EMISSION");
            }
        }

        private static bool HasSavedProperty(Material mat, string arrayPath, string propName)
        {
            SerializedObject so = new SerializedObject(mat);
            SerializedProperty arr = so.FindProperty(arrayPath);
            if (arr == null || !arr.isArray) return false;

            for (int i = 0; i < arr.arraySize; i++)
            {
                SerializedProperty first = arr.GetArrayElementAtIndex(i).FindPropertyRelative("first");
                if (first != null && first.stringValue == propName) return true;
            }
            return false;
        }

        private static Texture TryGetTexture(Material mat, string propName, out Vector2 scale, out Vector2 offset)
        {
            scale = Vector2.one;
            offset = Vector2.zero;

            if (mat.HasProperty(propName))
            {
                Texture tex = mat.GetTexture(propName);
                if (tex != null)
                {
                    scale = mat.GetTextureScale(propName);
                    offset = mat.GetTextureOffset(propName);
                    return tex;
                }
            }

            // Fallback：當原 Shader 缺失（Hidden/InternalErrorShader，例如 HDRP 專案材質）時直接從 m_SavedProperties 讀取
            SerializedObject so = new SerializedObject(mat);
            SerializedProperty texEnvs = so.FindProperty("m_SavedProperties.m_TexEnvs");
            if (texEnvs != null && texEnvs.isArray)
            {
                for (int i = 0; i < texEnvs.arraySize; i++)
                {
                    SerializedProperty elem = texEnvs.GetArrayElementAtIndex(i);
                    SerializedProperty first = elem.FindPropertyRelative("first");
                    if (first != null && first.stringValue == propName)
                    {
                        SerializedProperty second = elem.FindPropertyRelative("second");
                        if (second != null)
                        {
                            Texture tex = second.FindPropertyRelative("m_Texture")?.objectReferenceValue as Texture;
                            if (tex != null)
                            {
                                SerializedProperty sc = second.FindPropertyRelative("m_Scale");
                                SerializedProperty of = second.FindPropertyRelative("m_Offset");
                                if (sc != null) scale = sc.vector2Value;
                                if (of != null) offset = of.vector2Value;
                                return tex;
                            }
                        }
                    }
                }
            }

            return null;
        }

        private static bool TryGetColor(Material mat, string propName, out Color color)
        {
            color = Color.white;
            if (mat.HasProperty(propName))
            {
                color = mat.GetColor(propName);
                return true;
            }

            SerializedObject so = new SerializedObject(mat);
            SerializedProperty colors = so.FindProperty("m_SavedProperties.m_Colors");
            if (colors != null && colors.isArray)
            {
                for (int i = 0; i < colors.arraySize; i++)
                {
                    SerializedProperty elem = colors.GetArrayElementAtIndex(i);
                    SerializedProperty first = elem.FindPropertyRelative("first");
                    if (first != null && first.stringValue == propName)
                    {
                        SerializedProperty second = elem.FindPropertyRelative("second");
                        if (second != null)
                        {
                            color = second.colorValue;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool TryGetFloat(Material mat, string propName, out bool found)
        {
            found = mat.HasProperty(propName) || HasSavedProperty(mat, "m_SavedProperties.m_Floats", propName);
            return found;
        }

        private static float ReadFloatFallback(Material mat, string propName, float fallback)
        {
            if (mat.HasProperty(propName)) return mat.GetFloat(propName);

            SerializedObject so = new SerializedObject(mat);
            SerializedProperty floats = so.FindProperty("m_SavedProperties.m_Floats");
            if (floats != null && floats.isArray)
            {
                for (int i = 0; i < floats.arraySize; i++)
                {
                    SerializedProperty elem = floats.GetArrayElementAtIndex(i);
                    SerializedProperty first = elem.FindPropertyRelative("first");
                    if (first != null && first.stringValue == propName)
                    {
                        SerializedProperty second = elem.FindPropertyRelative("second");
                        if (second != null) return second.floatValue;
                    }
                }
            }

            return fallback;
        }
    }
}
