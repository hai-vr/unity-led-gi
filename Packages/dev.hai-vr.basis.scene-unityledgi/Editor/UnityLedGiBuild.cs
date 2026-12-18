using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityLedGi.EditorTools
{
    /// <summary>
    /// Builds the world bundle like the BasisScene inspector does (Windows). Run without -quit; the editor exits when done.
    /// -executeMethod UnityLedGi.EditorTools.UnityLedGiBuild.Run -ledResult C:/path/result.txt
    /// </summary>
    public static class UnityLedGiBuild
    {
        public static async void Run()
        {
            var args = Environment.GetCommandLineArgs();
            var resultPath = args[Array.IndexOf(args, "-ledResult") + 1];
            var code = 2;
            string result;
            try
            {
                var scene = EditorSceneManager.OpenScene(UnityLedGiConvert.BasisScenePath, OpenSceneMode.Single);
                var type = Find("BasisScene");
                var basis = (Component)UnityEngine.Object.FindObjectsByType(type, FindObjectsInactive.Include).FirstOrDefault() ?? throw new Exception("No BasisScene");
                var field = type.GetField("BasisBundleDescription");
                var description = field.GetValue(basis);
                description.GetType().GetField("AssetBundleName")?.SetValue(description, UnityLedGiConvert.BundleName);
                description.GetType().GetField("AssetBundleDescription")?.SetValue(description, UnityLedGiConvert.DisplayName);
                field.SetValue(basis, description);
                EditorUtility.SetDirty(basis);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                var task = (Task)Find("BasisBundleBuild").GetMethod("SceneBundleBuild")
                    .Invoke(null, new object[] { null, basis, new List<BuildTarget> { BuildTarget.StandaloneWindows64 }, false, "" });
                await task;
                var tuple = task.GetType().GetProperty("Result").GetValue(task);
                var ok = (bool)tuple.GetType().GetField("Item1").GetValue(tuple);
                result = (ok ? "BUILD OK: " : "BUILD FAILED: ") + tuple.GetType().GetField("Item2").GetValue(tuple);
                code = ok ? 0 : 1;
            }
            catch (Exception e) { result = "EXCEPTION " + e; }
            File.WriteAllText(resultPath, result);
            EditorApplication.Exit(code);
        }

        private static Type Find(string name)
            => AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } }).First(t => t.Name == name);
    }
}
