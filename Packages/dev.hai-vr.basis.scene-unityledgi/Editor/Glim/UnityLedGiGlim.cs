using System.Linq;
using System.Text;
using Glim;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityLedGi.EditorTools
{
    /// <summary>
    /// Sets up and bakes the Adaptive Probe Volume (and lightmaps, if any) with the Glim lightmapper. Batch entry points, all need graphics:
    ///   UnityLedGi.EditorTools.UnityLedGiGlim.Prepare   (with -quit)
    ///   UnityLedGi.EditorTools.UnityLedGiGlim.Bake      (without -quit: the editor exits when done)
    ///   UnityLedGi.EditorTools.UnityLedGiGlim.BakeReflections -reflectionPasses 3   (with -quit, a fresh session)
    /// The scene has no lights: the probes keep a black baseline and the LED light is added to them at run time (LedGiCilboxStage).
    /// </summary>
    public static class UnityLedGiGlim
    {
        private const string BakeFolder = UnityLedGiConvert.Dir + "/UnityLedGi";
        private const string GroupPath = BakeFolder + "/World Lightmap Group.asset";
        private const string BakingSetPath = BakeFolder + "/Probe Baking Set.asset";

        public static void Prepare()
        {
            var log = new StringBuilder();
            var scene = EditorSceneManager.OpenScene(UnityLedGiConvert.BasisScenePath, OpenSceneMode.Single);
            if (!AssetDatabase.IsValidFolder(BakeFolder)) AssetDatabase.CreateFolder(UnityLedGiConvert.Dir, "UnityLedGi");

            // Glim needs static geometry (it also shadows the probes)
            foreach (var r in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true)))
            {
                GameObjectUtility.SetStaticEditorFlags(r.gameObject, GameObjectUtility.GetStaticEditorFlags(r.gameObject) | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);
                log.AppendLine("static: " + r.name);
            }

            var baker = Object.FindAnyObjectByType<GlimLightmapper>();
            if (!baker) baker = new GameObject("Glim Lightmapper") { tag = "EditorOnly" }.AddComponent<GlimLightmapper>();
            var group = AssetDatabase.LoadAssetAtPath<GlimLightmapGroup>(GroupPath);
            if (group == null)
            {
                group = ScriptableObject.CreateInstance<GlimLightmapGroup>();
                AssetDatabase.CreateAsset(group, GroupPath);
            }
            group.resolution = (Glim.Resolution)1024;
            group.scaleExponent = 1f;
            group.holeFilling = true;
            group.packingIterations = 30;
            group.denoise = true;
            EditorUtility.SetDirty(group);
            baker.group = group;
            baker.lightmapMode = LightmapMode.MonoSH;
            baker.lightFalloff = LightFalloffType.LegacyBIRP;
            baker.directLightSamples = 64;
            baker.directEmissionSamples = 64;
            baker.indirectSamples = 256;
            baker.bounces = 2;
            baker.hardwareRayTracing = true;
            baker.lightTree = true;
            baker.lightProbeSamples = 256;
            baker.lightProbeRadius = 0.1f;
            baker.lightProbeDeringing = true;
            baker.bakeReflectionProbes = false; // separate session
            EditorUtility.SetDirty(baker);

            // Probe volume over the stage volume (the compute shader lattice covers the same box)
            var stage = Object.FindAnyObjectByType<LedGiCilbox.LedGiCilboxStage>();
            var bounds = new Bounds(stage.volumeMin + stage.volumeSize * 0.5f, stage.volumeSize + Vector3.one * 1f);
            foreach (var old in Object.FindObjectsByType<ProbeVolume>(FindObjectsInactive.Include)) Object.DestroyImmediate(old.gameObject);
            var volume = new GameObject("Adaptive Probe Volume");
            volume.transform.position = bounds.center;
            var pv = volume.AddComponent<ProbeVolume>();
            pv.mode = ProbeVolume.Mode.Local;
            pv.size = bounds.size;

            AssetDatabase.DeleteAsset(BakingSetPath);
            var set = ScriptableObject.CreateInstance<ProbeVolumeBakingSet>();
            typeof(ProbeVolumeBakingSet).GetMethod("SetDefaults", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.Invoke(set, null);
            AssetDatabase.CreateAsset(set, BakingSetPath);
            var so = new SerializedObject(set);
            so.FindProperty("minDistanceBetweenProbes").floatValue = UnityLedGiConvert.Current.ProbeSpacing; // the LED lattice step is 0.5 m and must divide every probe spacing
            so.FindProperty("settings.dilationSettings.enableDilation").boolValue = true;
            so.FindProperty("settings.virtualOffsetSettings.useVirtualOffset").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
            log.AppendLine("baking set TryAddScene: " + set.TryAddScene(AssetDatabase.AssetPathToGUID(UnityLedGiConvert.BasisScenePath)));
            EditorUtility.SetDirty(set);

            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.AppendLine("probe volume centre " + bounds.center + " size " + bounds.size);
            Debug.Log("[UnityLedGiGlim] prepared:\n" + log);
        }

        public static void Bake()
        {
            var scene = EditorSceneManager.OpenScene(UnityLedGiConvert.BasisScenePath, OpenSceneMode.Single);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene); // Glim reopens the scene while creating its lighting data
            Glim.BatchBake.Run();
        }

        public static void BakeReflections()
        {
            var scene = EditorSceneManager.OpenScene(UnityLedGiConvert.BasisScenePath, OpenSceneMode.Single);
            var snapshots = typeof(Lightmapping).GetMethod("BakeAllReflectionProbesSnapshots", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "-reflectionPasses");
            int passes = i >= 0 ? int.Parse(args[i + 1]) : 3;
            for (int p = 0; p < passes; p++) snapshots.Invoke(null, null); // each pass sees the one before in the reflections
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log($"[UnityLedGiGlim] reflection probes done ({passes} passes); lightmaps={LightmapSettings.lightmaps.Length}");
        }
    }
}
