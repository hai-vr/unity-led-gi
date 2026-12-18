using System.IO;
using System.Linq;
using System.Reflection;
using LedGiCilbox;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityLedGi.EditorTools
{
    /// <summary>
    /// Renders the stage in edit mode with the Cilbox stage script driven by hand (Update by reflection), to see the LED light on
    /// receivers and on probe-lit objects (white spheres). Read only (the scene is not saved), needs graphics:
    /// -executeMethod UnityLedGi.EditorTools.UnityLedGiProof.Run -ledShots C:/folder [-ledFrames 200] [-ledNoApv] -quit
    /// </summary>
    public static class UnityLedGiProof
    {
        private static string Arg(string name, string fallback)
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        public static void Run()
        {
            var folder = Arg("-ledShots", "C:/Temp/ledshots");
            int frames = int.Parse(Arg("-ledFrames", "200"));
            bool noApv = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-ledNoApv") >= 0;
            Directory.CreateDirectory(folder);
            var scene = EditorSceneManager.OpenScene(UnityLedGiConvert.BasisScenePath, OpenSceneMode.Single);
            var stage = Object.FindAnyObjectByType<LedGiCilboxStage>();
            if (noApv) stage.apvCompute = null;
            stage.apvDebugConstant = float.Parse(Arg("-ledApvConstant", "0"));

            // probe-lit test objects: white spheres (dynamic, plain URP Lit)
            var lit = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = Color.white };
            lit.SetFloat("_Smoothness", 0.1f);
            Vector3[] spots = { new Vector3(0f, 1f, 1.8f), new Vector3(-3.5f, 1f, 0.5f), new Vector3(3f, 1f, -1f), new Vector3(0f, 1f, 5f) };
            foreach (var p in spots)
            {
                var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                s.name = "ProofSphere";
                s.transform.position = p;
                s.GetComponent<Renderer>().sharedMaterial = lit;
                Object.DestroyImmediate(s.GetComponent<Collider>());
            }

            var camera = new GameObject("shot camera").AddComponent<Camera>();
            camera.fieldOfView = 70;
            camera.nearClipPlane = 0.05f;
            camera.allowHDR = true;
            camera.gameObject.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = false;
            var target = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var image = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            var update = typeof(LedGiCilboxStage).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
            camera.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -3.8f), Quaternion.LookRotation(new Vector3(0, -0.1f, 1)));
            for (int i = 0; i < frames; i++)
            {
                var request = new RenderPipeline.StandardRequest { destination = target };
                RenderPipeline.SubmitRenderRequest(camera, request);
                update.Invoke(stage, null);
            }
            var pool = Shader.GetGlobalTexture("_APVResL0_L1Rx");
            Debug.Log($"[UnityLedGiProof] after {frames} frames: APV pool {(pool ? pool.width + "x" + pool.height : "none")}, ShR {(Shader.GetGlobalTexture("_LedGiShR") ? "set" : "none")}");

            void Shoot(string name, Vector3 pos, Vector3 look)
            {
                camera.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(look - pos));
                for (int i = 0; i < 3; i++)
                {
                    var request = new RenderPipeline.StandardRequest { destination = target };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    update.Invoke(stage, null);
                }
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                image.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes($"{folder}/{name}.jpg", image.EncodeToJPG(88));
                // mean colour of the centre of the picture
                var c = image.GetPixels(500, 260, 280, 200);
                Color sum = Color.black; foreach (var p in c) sum += p;
                Debug.Log($"[UnityLedGiProof] {name}: centre mean {sum / c.Length}");
            }
            for (int k = 0; k < spots.Length; k++)
                Shoot("s" + k, spots[k] + new Vector3(2.2f, 0.2f, 0f), spots[k]);
            Shoot("front", new Vector3(0, 1.6f, -3.8f), new Vector3(0, 1.2f, 3f));
            Shoot("sphereWall", new Vector3(0, 1.3f, -0.5f), new Vector3(0, 1f, 1.8f));
            Shoot("sphereSide", new Vector3(-1.5f, 1.3f, -0.5f), new Vector3(-3.5f, 1f, 0.5f));
            Shoot("behind", new Vector3(0, 1.3f, 8f), new Vector3(0, 1f, 5f));
            Shoot("top", new Vector3(0, 5.5f, -0.5f), new Vector3(0, 0, 1f));
        }
    }
}
