using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using LedGiCilbox;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityLedGi.EditorTools
{
    /// <summary>
    /// Makes the Basis world from the package's Basic Stage sample: the real LedGiStage (a render pass, not allowed in Cilbox) is
    /// replaced by LedGiCilboxStage, which carries the same panels as flat arrays.
    /// -executeMethod UnityLedGi.EditorTools.UnityLedGiConvert.CreateScene
    /// </summary>
    public static class UnityLedGiConvert
    {
        /// <summary>One sample scene to make a Basis world from. Chosen with -ledTarget (basic: the Basic Stage sample, default; arena: the Arena demo).</summary>
        public sealed class Target
        {
            public string Source, Scene, Bundle, Display;
            /// <summary>Components of the source scene that cannot run in Cilbox (compiled demo scripts) and are removed.</summary>
            public string[] Strip = new string[0];
            /// <summary>Where the player appears (on the floor, facing +z).</summary>
            public Vector3 Spawn = new Vector3(0f, 0.2f, -3.5f);
            /// <summary>Objects that get no collider (decoration: the crowd, the people, the bars).</summary>
            public string[] NoCollider = new string[0];
            /// <summary>Distance between the probes of the baked APV. The 0.5 m lattice of the stage divides it.</summary>
            public float ProbeSpacing = 0.5f;
        }

        public const string Dir = "Packages/dev.hai-vr.basis.scene-unityledgi/Content/BasicStage";
        public static readonly Target BasicStage = new Target
        {
            Source = Dir + "/LedGiBasicStage.unity",
            Scene = Dir + "/UnityLedGi.unity",
            Bundle = "scene-unity-led-gi",
            Display = "Unity LED GI",
        };
        public static readonly Target Arena = new Target
        {
            Source = "Assets/_LedGi/Demo/Scenes/LedGiArena.unity",
            Scene = "Packages/dev.hai-vr.basis.scene-unityledgi/Content/Arena/UnityLedGiArena.unity",
            Bundle = "scene-unity-leg-gi-sample-led-gi-arena",
            Display = "Unity LED GI Arena",
            Strip = new[] { "LedGiBars", "LedGiLightMover", "LedGiFlyers" },
            // on the floor of the arena between the stands and the stage, looking at the LED walls
            Spawn = new Vector3(0f, 0.2f, -12f),
            NoCollider = new[] { "Person", "Crowd", "LedBars" },
            ProbeSpacing = 2f,
        };

        public static Target Current
        {
            get
            {
                var args = Environment.GetCommandLineArgs();
                var i = Array.IndexOf(args, "-ledTarget");
                return i >= 0 && i + 1 < args.Length && args[i + 1] == "arena" ? Arena : BasicStage;
            }
        }

        public static string SourceScene => Current.Source;
        public static string BasisScenePath => Current.Scene;
        public static string BundleName => Current.Bundle;
        public static string DisplayName => Current.Display;
        public const string ComputePath = "Packages/com.yothuba3.led-gi/Shaders/LedGi.compute";
        public const string ApvComputePath = "Packages/dev.hai-vr.basis.scene-unityledgi/Scripts/LedGiApv.compute";

        private static string ResultPath()
        {
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, "-ledResult");
            return i >= 0 ? args[i + 1] : null;
        }

        private static void WriteResult(string text)
        {
            Debug.Log("[UnityLedGi] " + text);
            var path = ResultPath();
            if (path != null) File.WriteAllText(path, text);
        }

        private static Type FindType(string name)
            => AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                .FirstOrDefault(t => t.Name == name) ?? throw new Exception("Type not found: " + name);

        private static SerializedProperty Find(SerializedObject so, string path)
            => so.FindProperty(path) ?? throw new Exception("No property " + path);

        private static IEnumerable<GameObject> AllObjects(UnityEngine.SceneManagement.Scene scene)
            => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject);

        public static void CreateScene()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BasisScenePath));
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BasisScenePath) != null) AssetDatabase.DeleteAsset(BasisScenePath);
                if (!AssetDatabase.CopyAsset(SourceScene, BasisScenePath)) throw new Exception("Could not copy " + SourceScene);
                var scene = EditorSceneManager.OpenScene(BasisScenePath, OpenSceneMode.Single);
                var log = new StringBuilder();

                // 1. the real stage -> flat arrays
                var stageType = FindType("LedGiStage");
                var stage = (Component)UnityEngine.Object.FindObjectsByType(stageType, FindObjectsInactive.Include).FirstOrDefault() ?? throw new Exception("No LedGiStage in the scene");
                var so = new SerializedObject(stage);
                var panels = Find(so, "panels");
                int n = panels.arraySize;
                var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath) ?? throw new Exception("No " + ComputePath);

                var go = new GameObject("LedGiCilboxStage");
                var cs = go.AddComponent<LedGiCilboxStage>();
                cs.compute = compute;
                cs.apvCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ApvComputePath);
                cs.volumeMin = Find(so, "volumeMin").vector3Value;
                cs.volumeSize = Find(so, "volumeSize").vector3Value;
                var res = Find(so, "volumeResolution").vector3IntValue;
                cs.resX = res.x; cs.resY = res.y; cs.resZ = res.z;
                cs.tilesX = Find(so, "tilesX").intValue;
                cs.tilesY = Find(so, "tilesY").intValue;
                cs.intensity = Find(so, "intensity").floatValue;
                cs.normalBias = Find(so, "normalBias").floatValue;
                cs.smoothVolume = Find(so, "smoothVolume").boolValue ? 1 : 0;
                cs.patternMode = Find(so, "patternMode").intValue;
                cs.patternTime = Find(so, "patternTime").floatValue;
                cs.animate = Find(so, "animate").boolValue ? 1 : 0;
                cs.renderers = new Renderer[n];
                cs.origins = new Vector3[n]; cs.axisXs = new Vector3[n]; cs.axisYs = new Vector3[n]; cs.normals = new Vector3[n];
                cs.images = new Texture[n]; cs.kinds = new int[n]; cs.sts = new Vector4[n]; cs.mainProps = new string[n]; cs.gains = new float[n];
                for (int i = 0; i < n; i++)
                {
                    var p = panels.GetArrayElementAtIndex(i);
                    var renderer = (Renderer)p.FindPropertyRelative("renderer").objectReferenceValue;
                    var image = (Texture)p.FindPropertyRelative("image").objectReferenceValue;
                    cs.renderers[i] = renderer;
                    cs.origins[i] = p.FindPropertyRelative("origin").vector3Value;
                    cs.axisXs[i] = p.FindPropertyRelative("axisX").vector3Value;
                    cs.axisYs[i] = p.FindPropertyRelative("axisY").vector3Value;
                    cs.normals[i] = p.FindPropertyRelative("normal").vector3Value;
                    cs.gains[i] = p.FindPropertyRelative("brightness").floatValue;
                    var material = renderer != null ? renderer.sharedMaterial : null;
                    string prop = MainTextureProperty(material);
                    cs.mainProps[i] = prop ?? "";
                    cs.sts[i] = new Vector4(1, 1, 0, 0);
                    if (prop != null)
                    {
                        var s = material.GetTextureScale(prop); var o = material.GetTextureOffset(prop);
                        cs.sts[i] = new Vector4(s.x, s.y, o.x, o.y);
                    }
                    int kind = 0;
                    if (image != null) { kind = 1; cs.images[i] = image; }
                    else if (prop != null && material.GetTexture(prop) != null) { kind = 2; cs.images[i] = material.GetTexture(prop); }
                    else cs.sts[i] = new Vector4(1, 1, 0, 0);
                    cs.kinds[i] = kind;
                    if (p.FindPropertyRelative("curved").boolValue) log.AppendLine("WARNING: panel " + i + " is curved; the Cilbox stage treats it as flat");
                    log.AppendLine($"panel {i}: {(renderer != null ? renderer.name : "(none)")} kind {kind} prop {prop} st {cs.sts[i]}");
                }
                foreach (var name in Current.Strip)
                {
                    var type = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } }).FirstOrDefault(t => t.Name == name);
                    if (type == null) continue;
                    foreach (var component in UnityEngine.Object.FindObjectsByType(type, FindObjectsInactive.Include))
                    {
                        log.AppendLine("removed " + name + " from " + ((Component)component).gameObject.name);
                        UnityEngine.Object.DestroyImmediate(component);
                    }
                }
                // scripts of the source project that are not in this one (the demo scripts) leave missing components behind
                foreach (var g in AllObjects(scene))
                {
                    int removed = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(g);
                    if (removed > 0) log.AppendLine("removed " + removed + " missing script(s) from " + g.name);
                }
                var stageObject = stage.gameObject;
                UnityEngine.Object.DestroyImmediate(stage);
                // the fog and the other stage components that the real stage used are not carried over
                log.AppendLine("replaced LedGiStage by LedGiCilboxStage (" + n + " panels)");
                if (stageObject.GetComponents<Component>().Length == 1 && stageObject.transform.childCount == 0)
                    UnityEngine.Object.DestroyImmediate(stageObject);

                // 2. Basis scene
                var cam = AllObjects(scene).Select(g => g.GetComponent<Camera>()).FirstOrDefault(c => c != null);
                var spawn = new GameObject("SpawnPoint");
                spawn.transform.position = Current.Spawn;
                spawn.transform.rotation = Quaternion.identity;
                AddColliders(scene, log);
                var basisHolder = new GameObject("BasisScene");
                var basisScene = basisHolder.AddComponent(FindType("BasisScene"));
                var bso = new SerializedObject(basisScene);
                Find(bso, "BasisBundleDescription.AssetBundleName").stringValue = BundleName;
                Find(bso, "BasisBundleDescription.AssetBundleDescription").stringValue = DisplayName;
                if (string.IsNullOrEmpty(Find(bso, "BasisBundleDescription.ContentGroupId").stringValue))
                    Find(bso, "BasisBundleDescription.ContentGroupId").stringValue = (string)FindType("BasisGenerateUniqueID").GetMethod("GenerateUniqueID", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
                Find(bso, "SpawnPoint").objectReferenceValue = spawn.transform;
                if (cam != null) Find(bso, "MainCamera").objectReferenceValue = cam;
                Find(bso, "RespawnHeight").floatValue = -50f;
                bso.ApplyModifiedPropertiesWithoutUndo();
                basisHolder.AddComponent(FindType("CilboxSceneBasis"));
                log.AppendLine("added BasisScene + CilboxSceneBasis");

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                WriteResult(log.ToString());
            }
            catch (Exception e)
            {
                WriteResult("EXCEPTION " + e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        /// <summary>
        /// The sample scenes have no colliders (the real stage does not need any), so the player would fall through the floor.
        /// Solid primitives get the collider of their shape; custom meshes and anything in NoCollider are left alone.
        /// </summary>
        private static void AddColliders(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
        {
            int added = 0, skipped = 0;
            foreach (var g in AllObjects(scene))
            {
                var renderer = g.GetComponent<MeshRenderer>();
                var filter = g.GetComponent<MeshFilter>();
                if (renderer == null || filter == null || filter.sharedMesh == null || g.GetComponent<Collider>() != null) continue;
                if (Current.NoCollider.Any(n => g.name.StartsWith(n)) || g.name.StartsWith("LED")) { skipped++; continue; }
                switch (filter.sharedMesh.name)
                {
                    case "Cube": g.AddComponent<BoxCollider>(); break;
                    case "Sphere": g.AddComponent<SphereCollider>(); break;
                    case "Capsule": g.AddComponent<CapsuleCollider>(); break;
                    case "Cylinder": g.AddComponent<CapsuleCollider>(); break;
                    default: log.AppendLine("no collider for " + g.name + " (mesh " + filter.sharedMesh.name + ")"); skipped++; continue;
                }
                added++;
            }
            log.AppendLine("colliders added: " + added + ", skipped: " + skipped);
        }

        /// <summary>
        /// Applies the spawn and the colliders to a scene that was converted (and baked) before, without copying the sample again,
        /// so that the baked lighting is kept. -executeMethod UnityLedGi.EditorTools.UnityLedGiConvert.PatchWorld [-ledTarget arena]
        /// </summary>
        public static void PatchWorld()
        {
            try
            {
                var scene = EditorSceneManager.OpenScene(BasisScenePath, OpenSceneMode.Single);
                var log = new StringBuilder();
                var spawn = AllObjects(scene).FirstOrDefault(g => g.name == "SpawnPoint") ?? throw new Exception("No SpawnPoint");
                spawn.transform.SetPositionAndRotation(Current.Spawn, Quaternion.identity);
                AddColliders(scene, log);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                WriteResult(log.ToString());
            }
            catch (Exception e)
            {
                WriteResult("EXCEPTION " + e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        private static string MainTextureProperty(Material material)
        {
            if (material == null || material.shader == null) return null;
            var shader = material.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
                if (shader.GetPropertyType(i) == UnityEngine.Rendering.ShaderPropertyType.Texture
                    && (shader.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.MainTexture) != 0)
                    return shader.GetPropertyName(i);
            foreach (var name in new[] { "_BaseMap", "_MainTex" })
            {
                int index = shader.FindPropertyIndex(name);
                if (index >= 0 && shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Texture) return name;
            }
            return null;
        }

        /// <summary>What the Cilbox scene box refuses in the script (the same scan as the Basis creator window). -executeMethod ...CilboxCheck</summary>
        public static void CilboxCheck()
        {
            var sb = new StringBuilder();
            try
            {
                Type Find2(string n) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(n, false)).FirstOrDefault(t => t != null);
                var scanner = Find2("Basis.Shims.Editor.BasisCilboxScriptScanner") ?? throw new Exception("no scanner");
                var model = Find2("Basis.Shims.Editor.BasisCilboxPermissionModel") ?? throw new Exception("no model");
                var kindType = Find2("Basis.Shims.Editor.CilboxBoxKind");
                var scene = Enum.Parse(kindType, "Scene");
                var box = model.GetMethod("Box").Invoke(null, new[] { scene });
                var scan = scanner.GetMethod("Scan").Invoke(null, new object[] { typeof(LedGiCilboxStage) });
                int blocked = 0;
                sb.AppendLine("model load error: " + model.GetProperty("LoadError").GetValue(null));
                sb.AppendLine("probe null: " + (box.GetType().GetField("Probe").GetValue(box) == null) + ", common types: " + ((System.Collections.IEnumerable)model.GetProperty("CommonTypes").GetValue(null)).Cast<object>().Count());
                sb.AppendLine("cilboxable attribute: " + scan.GetType().GetField("HasCilboxableAttribute").GetValue(scan));
                sb.AppendLine("unreadable methods: " + scan.GetType().GetField("UnreadableMethods").GetValue(scan));
                foreach (var issue in (System.Collections.IEnumerable)scan.GetType().GetField("Issues").GetValue(scan))
                    sb.AppendLine("ISSUE: " + issue.GetType().GetField("TitleKey").GetValue(issue) + " " + issue.GetType().GetField("Detail").GetValue(issue));
                var common = ((System.Collections.IEnumerable)model.GetProperty("CommonTypes").GetValue(null)).Cast<string>().ToList();
                var extra = ((System.Collections.IEnumerable)box.GetType().GetField("ExtraTypes").GetValue(box)).Cast<string>().ToList();
                var wild = model.GetMethod("WildcardMatches");
                bool TypeOk(Type t)
                {
                    while (t.IsByRef || t.IsArray || t.IsPointer) t = t.GetElementType();
                    if (t.IsGenericType) { foreach (var g in t.GetGenericArguments()) if (!TypeOk(g)) return false; t = t.GetGenericTypeDefinition(); }
                    var name = t.FullName;
                    foreach (var pattern in common.Concat(extra)) if (pattern == name || (pattern.Contains("*") && (bool)wild.Invoke(null, new object[] { pattern, name }))) return true;
                    return false;
                }
                var pins = model.GetMethod("TryGetMethodPins");
                bool MethodOk(Type dt, MethodBase m, out string why)
                {
                    why = null;
                    var args = new object[] { box, dt, null, null };
                    bool pinned = (bool)pins.Invoke(null, args);
                    if (pinned && !((HashSet<string>)args[2]).Contains(m.Name)) { why = "not in the method list of " + dt.Name; return false; }
                    foreach (var prm in m.GetParameters()) if (!TypeOk(prm.ParameterType)) { why = "parameter type " + prm.ParameterType; return false; }
                    if (m is MethodInfo mi && mi.ReturnType != typeof(void) && !TypeOk(mi.ReturnType)) { why = "return type " + mi.ReturnType; return false; }
                    return true;
                }
                foreach (var typeRef in (System.Collections.IEnumerable)scan.GetType().GetField("Types").GetValue(scan))
                {
                    var t = (Type)typeRef.GetType().GetField("DeclaringType").GetValue(typeRef);
                    if (!TypeOk(t)) { blocked++; sb.AppendLine("BLOCKED type " + t.FullName); }
                }
                foreach (var r in (System.Collections.IEnumerable)scan.GetType().GetField("Fields").GetValue(scan))
                {
                    var member = (FieldInfo)r.GetType().GetField("Member").GetValue(r);
                    var dt = (Type)r.GetType().GetField("DeclaringType").GetValue(r);
                    if (!TypeOk(dt) || !TypeOk(member.FieldType)) { blocked++; sb.AppendLine("BLOCKED field " + dt.Name + "." + member.Name); }
                }
                foreach (var r in (System.Collections.IEnumerable)scan.GetType().GetField("Methods").GetValue(scan))
                {
                    var member = (MethodBase)r.GetType().GetField("Member").GetValue(r);
                    var dt = (Type)r.GetType().GetField("DeclaringType").GetValue(r);
                    if (!TypeOk(dt)) { blocked++; sb.AppendLine("BLOCKED method (type) " + dt.Name + "." + member.Name); continue; }
                    if (!MethodOk(dt, member, out var why)) { blocked++; sb.AppendLine("BLOCKED method " + dt.Name + "." + member + ": " + why); }
                }
                sb.AppendLine("blocked: " + blocked);
            }
            catch (Exception e) { sb.AppendLine("EXCEPTION " + e); }
            WriteResult(sb.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
    }
}
