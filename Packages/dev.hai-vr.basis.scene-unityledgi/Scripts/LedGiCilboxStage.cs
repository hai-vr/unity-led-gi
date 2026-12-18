using Cilbox;
using UnityEngine;

namespace LedGiCilbox
{
    /// <summary>
    /// LED Panel GI (Yothuba3/unity-led-gi) as a Cilbox world script. It drives the package's own compute shader
    /// (LedGi.compute) and receiver shaders (LedGiLighting.hlsl) unchanged, so the real LedGiStage (a render pass and a
    /// CommandBuffer, neither allowed in Cilbox) is not needed.
    ///
    /// What is left out compared to the real stage: panel shadows (every panel uses the shared slot, and the shadow mask
    /// is white), the fog, bars, curved panels, panels lit directly, moving panels (the weights are baked once at start).
    /// All panel data is flattened into arrays by LedGiCilboxConvert, so no custom serializable class is needed.
    ///
    /// Cilbox cannot create a 3D RenderTexture (TextureDimension is not on the allowlist), so each volume is a copy of
    /// the Adaptive Probe Volume pool texture's descriptor, resized. The script therefore starts when the pool exists.
    /// </summary>
    [Cilboxable]
    public class LedGiCilboxStage : MonoBehaviour
    {
        public const int VideoWidth = 1920;
        public const int VideoHeight = 1080;
        private const int MaxPanels = 16;

        public ComputeShader compute;

        public Vector3 volumeMin = new Vector3(-6f, 0f, -4f);
        public Vector3 volumeSize = new Vector3(12f, 6f, 8f);
        public int resX = 24;
        public int resY = 12;
        public int resZ = 16;
        public int tilesX = 16;
        public int tilesY = 9;
        public float intensity = 6f;
        public float normalBias = 0.3f;
        public int smoothVolume = 1;
        public int patternMode = 5;
        public float patternTime = 5.2f;
        public int animate = 1;

        // one entry per panel
        public Renderer[] renderers;
        public Vector3[] origins;
        public Vector3[] axisXs;
        public Vector3[] axisYs;
        public Vector3[] normals;
        public Texture[] images;      // null: the test pattern
        public int[] kinds;           // 0 pattern, 1 the panel's own image, 2 the material's image
        public Vector4[] sts;         // tiling and offset of the image
        public string[] mainProps;    // the main texture property of the panel's shader (empty: none)
        public float[] gains;

        private int panelCount;
        private bool ready;
        private bool weightsDone;
        private int frame;
        private int slots = 2;

        private RenderTexture[] video;
        private RenderTexture[] down1;
        private RenderTexture[] down2;
        private RenderTexture[] down3;
        private RenderTexture tiles;
        private RenderTexture liveWeights;
        private RenderTexture shR;
        private RenderTexture shG;
        private RenderTexture shB;
        private GraphicsBuffer sampleBuffer;
        private MaterialPropertyBlock block;

        private int kPattern;
        private int kImage;
        private int kDownsample;
        private int kTileAverage;
        private int kVolumeUpdate;
        private int kWeightBake;

        private Vector4[] centers;
        private Vector4[] panelSlots;
        private Vector4[] updatePlanes;
        private bool announced;

        // ---- APV: the panels' light into the Adaptive Probe Volume (apv-video-light) ----
        public ComputeShader apvCompute;
        public float apvGain = 1f;
        public float apvDirectionGain = 1f;
        public Vector3 apvL1Sign = new Vector3(1f, 1f, 1f);
        public float apvDebugConstant = 0f;
        private const int ApvSettleFrames = 120;
        private const int ApvGroup = 4;
        private const float ApvStep = 0.5f;
        private RenderTexture[] apvBase;
        private Texture apvSnapshotOf;
        private int apvCopied;
        private int apvStable;
        private bool apvReported;
        private GraphicsBuffer apvCounters;
        private int apvWrites;

        private void Update()
        {
            if (compute == null || renderers == null || renderers.Length == 0) return;
            if (!ready)
            {
                TryCreate();
                if (!ready) return;
            }
            frame++;
            if (animate != 0) patternTime += Time.deltaTime;
            Frame();
            ApvUpdate();
        }

        private void OnDestroy()
        {
            if (apvBase != null) ApvRelease();
            if (apvCounters != null) { apvCounters.Release(); apvCounters = null; }
            ReleaseAll();
        }

        private static int Groups(int n, int size)
        {
            return (n + size - 1) / size;
        }

        private RenderTexture Make2D(int w, int h, bool point)
        {
            RenderTexture rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            rt.enableRandomWrite = true;
            rt.useMipMap = false;
            rt.filterMode = point ? FilterMode.Point : FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.Create();
            return rt;
        }

        // A volume: the descriptor (3D) of the APV pool, with the size of the LED volume
        private RenderTexture Make3D(RenderTexture like, int sl)
        {
            RenderTexture rt = new RenderTexture(like);
            rt.width = resX * sl;
            rt.height = resY;
            rt.volumeDepth = resZ;
            rt.format = RenderTextureFormat.ARGBHalf;
            rt.enableRandomWrite = true;
            rt.useMipMap = false;
            rt.autoGenerateMips = false;
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.Create();
            return rt;
        }

        private void TryCreate()
        {
            Texture pool = Shader.GetGlobalTexture("_APVResL0_L1Rx");
            RenderTexture poolRt = pool as RenderTexture;
            if (poolRt == null || poolRt.width <= 8) return; // URP binds a tiny black volume until the probes load

            panelCount = renderers.Length;
            if (panelCount > MaxPanels) panelCount = MaxPanels;
            kPattern = compute.FindKernel("Pattern");
            kImage = compute.FindKernel("Image");
            kDownsample = compute.FindKernel("Downsample");
            kTileAverage = compute.FindKernel("TileAverage");
            kVolumeUpdate = compute.FindKernel("VolumeUpdate");
            kWeightBake = compute.FindKernel("WeightBake");

            video = new RenderTexture[panelCount];
            down1 = new RenderTexture[panelCount];
            down2 = new RenderTexture[panelCount];
            down3 = new RenderTexture[panelCount];
            for (int i = 0; i < panelCount; i++)
            {
                video[i] = Make2D(VideoWidth, VideoHeight, false);
                down1[i] = Make2D(VideoWidth / 2, VideoHeight / 2, true);
                down2[i] = Make2D(VideoWidth / 4, VideoHeight / 4, true);
                down3[i] = Make2D(VideoWidth / 8, VideoHeight / 8, true);
            }
            tiles = Make2D(tilesX * panelCount, tilesY, true);
            shR = Make3D(poolRt, slots);
            shG = Make3D(poolRt, slots);
            shB = Make3D(poolRt, slots);

            int voxels = resX * resY * resZ;
            int tileCount = tilesX * panelCount * tilesY;
            liveWeights = Make2D(tileCount * 16, (voxels + 15) / 16, true);
            int perPanel = tilesX * tilesY * 4;
            sampleBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, panelCount * perPanel * 2, 16);

            // the centre of every voxel along each axis (a uniform grid)
            int longest = resX;
            if (resY > longest) longest = resY;
            if (resZ > longest) longest = resZ;
            centers = new Vector4[longest];
            for (int i = 0; i < longest; i++)
            {
                centers[i] = new Vector4(
                    volumeMin.x + (i + 0.5f) * volumeSize.x / resX,
                    volumeMin.y + (i + 0.5f) * volumeSize.y / resY,
                    volumeMin.z + (i + 0.5f) * volumeSize.z / resZ, 0f);
            }
            panelSlots = new Vector4[MaxPanels];
            updatePlanes = new Vector4[MaxPanels];
            for (int i = 0; i < MaxPanels; i++)
            {
                panelSlots[i] = Vector4.zero; // every panel is summed into the shared slot 0
                updatePlanes[i] = Vector4.zero;
            }
            block = new MaterialPropertyBlock();
            SetStaticGlobals();
            ready = true;
            Debug.Log("[LedGiCilboxStage] ready, " + panelCount + " panels, volume " + resX + "x" + resY + "x" + resZ);
        }

        private void ReleaseAll()
        {
            ready = false;
            weightsDone = false;
            if (sampleBuffer != null) { sampleBuffer.Release(); sampleBuffer = null; }
            ReleaseRt(tiles); tiles = null;
            ReleaseRt(liveWeights); liveWeights = null;
            ReleaseRt(shR); shR = null;
            ReleaseRt(shG); shG = null;
            ReleaseRt(shB); shB = null;
            if (video != null)
            {
                for (int i = 0; i < video.Length; i++)
                {
                    ReleaseRt(video[i]);
                    ReleaseRt(down1[i]);
                    ReleaseRt(down2[i]);
                    ReleaseRt(down3[i]);
                }
            }
            video = null;
        }

        private void ReleaseRt(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
        }


        private void ApvUpdate()
        {
            if (apvCompute == null) return;
            Texture l0 = Shader.GetGlobalTexture("_APVResL0_L1Rx");
            if (l0 == null || l0.width <= 8) return;
            if (apvBase != null && l0 != apvSnapshotOf) ApvRelease();
            if (apvBase == null)
            {
                apvStable++;
                if (apvStable < ApvSettleFrames) return;
                Texture l2 = Shader.GetGlobalTexture("_APVResL2_0");
                apvBase = new RenderTexture[l2 != null && l2.width == l0.width ? 7 : 3];
                apvSnapshotOf = l0;
                apvCopied = 0;
            }
            if (apvCopied < apvBase.Length)
            {
                // one texture per frame (Basis limits the compute threads a world script may dispatch per frame)
                ApvSnapshot(apvCopied, (RenderTexture)l0);
                apvCopied++;
                return;
            }
            ApvWrite();
        }

        private string[] ApvNames()
        {
            string[] names = new string[7];
            names[0] = "L0_L1Rx";
            names[1] = "L1G_L1Ry";
            names[2] = "L1B_L1Rz";
            names[3] = "L2_0";
            names[4] = "L2_1";
            names[5] = "L2_2";
            names[6] = "L2_3";
            return names;
        }

        private Texture[] ApvPool()
        {
            string[] names = ApvNames();
            Texture[] pool = new Texture[7];
            for (int i = 0; i < 7; i++) pool[i] = Shader.GetGlobalTexture("_APVRes" + names[i]);
            return pool;
        }

        private void ApvSnapshot(int i, RenderTexture size)
        {
            Texture[] pool = ApvPool();
            apvBase[i] = new RenderTexture((RenderTexture)pool[i]);
            apvBase[i].enableRandomWrite = true;
            apvBase[i].Create();
            string kernelName = i == 0 ? "CopyFloat" : "CopyUnorm";
            int kernel = apvCompute.FindKernel(kernelName);
            apvCompute.SetTexture(kernel, "_CopyFrom", pool[i]);
            apvCompute.SetTexture(kernel, i == 0 ? "_CopyToFloat" : "_CopyToUnorm", apvBase[i]);
            int[] texels = new int[3];
            texels[0] = size.width;
            texels[1] = size.height;
            texels[2] = size.volumeDepth;
            apvCompute.SetInts("_CopySize", texels);
            apvCompute.Dispatch(kernel, (size.width + ApvGroup - 1) / ApvGroup, (size.height + ApvGroup - 1) / ApvGroup,
                (size.volumeDepth + ApvGroup - 1) / ApvGroup);
        }

        private void ApvRelease()
        {
            for (int i = 0; i < apvBase.Length; i++)
            {
                if (apvBase[i] == null) continue;
                apvBase[i].Release();
                Destroy(apvBase[i]);
            }
            apvBase = null;
            apvStable = 0;
        }

        private void ApvWrite()
        {
            int kernel = apvCompute.FindKernel("Apply");
            if (apvBase.Length == 7) apvCompute.EnableKeyword("PROBE_VOLUMES_L2");
            else apvCompute.DisableKeyword("PROBE_VOLUMES_L2");
            Texture[] pool = ApvPool();
            string[] names = ApvNames();
            for (int i = 0; i < apvBase.Length; i++)
            {
                apvCompute.SetTexture(kernel, "_Base_" + names[i], apvBase[i]);
                apvCompute.SetTexture(kernel, "_Out_" + names[i], pool[i]);
            }
            apvCompute.SetTexture(kernel, "_LedShR", shR);
            apvCompute.SetTexture(kernel, "_LedShG", shG);
            apvCompute.SetTexture(kernel, "_LedShB", shB);
            apvCompute.SetVector("_LedVolMin", new Vector4(volumeMin.x, volumeMin.y, volumeMin.z, 0f));
            apvCompute.SetVector("_LedVolSize", new Vector4(volumeSize.x, volumeSize.y, volumeSize.z, 0f));
            apvCompute.SetVector("_LedRes", new Vector4(resX, resY, resZ, 2f));
            apvCompute.SetVector("_LedGain", new Vector4(apvGain, apvDirectionGain, 1f, 0f)); // slot 1: in front of the panels
            apvCompute.SetVector("_L1Sign", new Vector4(apvL1Sign.x, apvL1Sign.y, apvL1Sign.z, apvDebugConstant));
            int nx = Mathf.CeilToInt(volumeSize.x / ApvStep) + 1;
            int ny = Mathf.CeilToInt(volumeSize.y / ApvStep) + 1;
            int nz = Mathf.CeilToInt(volumeSize.z / ApvStep) + 1;
            apvCompute.SetVector("_LatticeMin", new Vector4(volumeMin.x, volumeMin.y, volumeMin.z, 0f));
            apvCompute.SetFloat("_LatticeStep", ApvStep);
            if (apvCounters == null) apvCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            apvCompute.SetBuffer(kernel, "_Counters", apvCounters);
            int[] count = new int[3];
            count[0] = nx;
            count[1] = ny;
            count[2] = nz;
            apvCompute.SetInts("_LatticeCount", count);
            apvCompute.Dispatch(kernel, (nx + ApvGroup - 1) / ApvGroup, (ny + ApvGroup - 1) / ApvGroup, (nz + ApvGroup - 1) / ApvGroup);
            apvWrites++;
            if (apvWrites == 30)
            {
                uint[] counts = new uint[4];
                apvCounters.GetData(counts);
                Debug.Log("[LedGiCilboxStage/APV] lattice points " + counts[0] + ", cells found " + counts[1] + ", on a probe " + counts[2]);
            }
            if (!apvReported)
            {
                apvReported = true;
                Debug.Log("[LedGiCilboxStage/APV] writing probes, lattice " + nx + "x" + ny + "x" + nz);
            }
        }

        // ---------------------------------------------------------------- globals

        private void SetStaticGlobals()
        {
            Shader.SetGlobalTexture("_LedGiShR", shR);
            Shader.SetGlobalTexture("_LedGiShG", shG);
            Shader.SetGlobalTexture("_LedGiShB", shB);
            Shader.SetGlobalTexture("_LedGiTiles", tiles);
            Shader.SetGlobalVector("_LedGiVolMin", new Vector4(volumeMin.x, volumeMin.y, volumeMin.z, 0f));
            Shader.SetGlobalVector("_LedGiVolInvSize", new Vector4(1f / volumeSize.x, 1f / volumeSize.y, 1f / volumeSize.z, 0f));
            // mode 7: one volume per panel slot, with the shadow mask (white here: no panel shadows)
            Shader.SetGlobalVector("_LedGiParams", new Vector4(intensity, normalBias, 7f, 0f));
            Vector4[] warp = new Vector4[1];
            warp[0] = Vector4.zero;
            Shader.SetGlobalVectorArray("_LedGiWarp", warp);
            Shader.SetGlobalVector("_LedGiWarpParams", Vector4.zero);
            Shader.SetGlobalFloat("_LedGiVolumeSmooth", smoothVolume != 0 ? 1f : 0f);
            Shader.SetGlobalVector("_LedGiAtlasParams", new Vector4(slots, resX, 0f, 0f));
            Shader.SetGlobalTexture("_LedGiShadowMask", Texture2D.whiteTexture);
            Shader.SetGlobalVector("_LedGiShadowMaskSize", new Vector4(1f, 1f, 1f, 1f));

            Vector4[] planeArray = new Vector4[MaxPanels];
            Vector4[] rectOrigins = new Vector4[MaxPanels];
            Vector4[] rectX = new Vector4[MaxPanels];
            Vector4[] rectY = new Vector4[MaxPanels];
            Vector4[] flatMargins = new Vector4[MaxPanels];
            Vector4[] flatPlanes = new Vector4[MaxPanels];
            Vector4[] flatOrigins = new Vector4[MaxPanels];
            Vector4[] flatX = new Vector4[MaxPanels];
            Vector4[] flatY = new Vector4[MaxPanels];
            for (int i = 0; i < MaxPanels; i++)
            {
                planeArray[i] = Vector4.zero;
                rectOrigins[i] = Vector4.zero;
                rectX[i] = new Vector4(1f, 0f, 0f, 0f);
                rectY[i] = new Vector4(0f, 1f, 0f, 0f);
                flatMargins[i] = Vector4.zero;
                flatPlanes[i] = Vector4.zero;
                flatOrigins[i] = Vector4.zero;
                flatX[i] = new Vector4(1f, 0f, 0f, 0f);
                flatY[i] = new Vector4(0f, 1f, 0f, 0f);
            }
            Vector3 cell = new Vector3(volumeSize.x / resX, volumeSize.y / resY, volumeSize.z / resZ);
            float flatMargin = 0f;
            for (int i = 0; i < panelCount; i++)
            {
                Vector3 n = normals[i].normalized;
                Vector3 dirX = axisXs[i].normalized;
                Vector3 dirY = axisYs[i].normalized;
                float extent = Mathf.Abs(n.x) * cell.x + Mathf.Abs(n.y) * cell.y + Mathf.Abs(n.z) * cell.z;
                float margin = Mathf.Max(extent, 0.5f * Mathf.Min(axisXs[i].magnitude, axisYs[i].magnitude));
                if (margin > flatMargin) flatMargin = margin;
                Vector4 plane = new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, origins[i]));
                updatePlanes[i] = plane;
                rectOrigins[i] = new Vector4(origins[i].x, origins[i].y, origins[i].z, 0f);
                rectX[i] = new Vector4(dirX.x, dirX.y, dirX.z, axisXs[i].magnitude);
                rectY[i] = new Vector4(dirY.x, dirY.y, dirY.z, axisYs[i].magnitude);
                // every panel is in the shared slot, so the flat list is the panel list
                flatMargins[i] = new Vector4(margin, 0f, 0f, 0f);
                flatPlanes[i] = plane;
                flatOrigins[i] = new Vector4(origins[i].x, origins[i].y, origins[i].z, extent);
                flatX[i] = rectX[i];
                flatY[i] = rectY[i];
            }
            Shader.SetGlobalVectorArray("_LedGiPanelPlaneArray", planeArray);
            Shader.SetGlobalVector("_LedGiPanelClip", new Vector4(1f / 0.02f, 0f, panelCount, 0f));
            Shader.SetGlobalVectorArray("_LedGiPanelOrigins", rectOrigins);
            Shader.SetGlobalVectorArray("_LedGiPanelAxesX", rectX);
            Shader.SetGlobalVectorArray("_LedGiPanelAxesY", rectY);
            Shader.SetGlobalVector("_LedGiFlatParams", new Vector4(panelCount, flatMargin, 1f, 0f));
            Shader.SetGlobalVectorArray("_LedGiFlatMargins", flatMargins);
            Shader.SetGlobalVectorArray("_LedGiFlatPlanes", flatPlanes);
            Shader.SetGlobalVectorArray("_LedGiFlatOrigins", flatOrigins);
            Shader.SetGlobalVectorArray("_LedGiFlatAxesX", flatX);
            Shader.SetGlobalVectorArray("_LedGiFlatAxesY", flatY);
            updateCellW = flatMargin;
        }

        private float updateCellW;

        // ---------------------------------------------------------------- per frame

        private void Frame()
        {
            // 1. every panel's image into its video target
            for (int i = 0; i < panelCount; i++)
            {
                Texture image = images != null && i < images.Length ? images[i] : null;
                if (image == null)
                {
                    compute.SetInt("_PatternMode", patternMode);
                    compute.SetFloat("_PatternTime", patternTime);
                    compute.SetVector("_PatternPixel", new Vector4(960f, 400f, 0.05f, 0f));
                    compute.SetVector("_PatternUv", new Vector4(i, 1f / panelCount, 1f - gains[i], 0f));
                    compute.SetTexture(kPattern, "_Dst", video[i]);
                    compute.Dispatch(kPattern, Groups(VideoWidth, 8), Groups(VideoHeight, 8), 1);
                }
                else if (frame % 15 == 1)
                {
                    Vector4 st = sts[i];
                    float scale = Mathf.Max(image.width * Mathf.Abs(st.x) / VideoWidth, image.height * Mathf.Abs(st.y) / VideoHeight);
                    float lod = Mathf.Clamp(Mathf.Log(Mathf.Max(scale, 1f), 2f), 0f, Mathf.Max(image.mipmapCount - 1, 0));
                    compute.SetVector("_ImageParams", new Vector4(lod, gains[i], (float)image.wrapModeU, (float)image.wrapModeV));
                    compute.SetVector("_ImageST", st);
                    compute.SetTexture(kImage, "_Image", image);
                    compute.SetTexture(kImage, "_Dst", video[i]);
                    compute.Dispatch(kImage, Groups(VideoWidth, 8), Groups(VideoHeight, 8), 1);
                }
                else continue;

                // 2. area average down to the tile colours
                Down(video[i], down1[i]);
                Down(down1[i], down2[i]);
                Down(down2[i], down3[i]);
                compute.SetInt("_TileBlock", down3[i].width / tilesX);
                compute.SetInt("_TileOffsetX", i * tilesX);
                compute.SetTexture(kTileAverage, "_Src", down3[i]);
                compute.SetTexture(kTileAverage, "_Dst", tiles);
                compute.Dispatch(kTileAverage, Groups(tilesX, 8), Groups(tilesY, 8), 1);
            }

            if (!weightsDone) BakeWeights();

            // 3. tiles x weights -> the volumes
            compute.SetInt("_VolSizeX", resX);
            compute.SetInt("_VolSizeY", resY);
            compute.SetInt("_VolSizeZ", resZ);
            compute.SetInt("_TileCountX", tilesX * panelCount);
            compute.SetInt("_TileCountY", tilesY);
            compute.SetInt("_WeightColumns", 16);
            compute.SetInt("_PanelAtlas", slots);
            compute.SetInt("_SharedSlot", 0);
            compute.SetInt("_MergeCount", 1);
            compute.SetVectorArray("_VoxelCenters", centers);
            compute.SetVector("_WarpParams", Vector4.zero);
            compute.SetInt("_PanelCount", panelCount);
            compute.SetVectorArray("_PanelSlots", panelSlots);
            compute.SetVectorArray("_PanelPlanes", updatePlanes);
            compute.SetVector("_UpdateVolMin", new Vector4(volumeMin.x, volumeMin.y, volumeMin.z, 0f));
            compute.SetVector("_UpdateVolCell", new Vector4(volumeSize.x / resX, volumeSize.y / resY, volumeSize.z / resZ, updateCellW));
            compute.SetFloat("_LedIntensity", intensity);
            compute.SetTexture(kVolumeUpdate, "_Weights", liveWeights);
            compute.SetTexture(kVolumeUpdate, "_Tiles", tiles);
            compute.SetTexture(kVolumeUpdate, "_ShR", shR);
            compute.SetTexture(kVolumeUpdate, "_ShG", shG);
            compute.SetTexture(kVolumeUpdate, "_ShB", shB);
            compute.Dispatch(kVolumeUpdate, Groups(resX * slots, 4), Groups(resY, 4), Groups(resZ, 4));

            if (frame % 15 == 1) SetRenderers();
        }

        private void Down(RenderTexture src, RenderTexture dst)
        {
            compute.SetTexture(kDownsample, "_Src", src);
            compute.SetTexture(kDownsample, "_Dst", dst);
            compute.Dispatch(kDownsample, Groups(dst.width, 8), Groups(dst.height, 8), 1);
        }

        // The form factors of every panel to every voxel (LedGiBaker), once: the panels do not move.
        private void BakeWeights()
        {
            weightsDone = true;
            int perPanel = tilesX * tilesY * 4;
            int voxels = resX * resY * resZ;
            Vector4[] packed = new Vector4[perPanel * 2];
            for (int p = 0; p < panelCount; p++)
            {
                Vector3 area = normals[p].normalized * ((axisXs[p].magnitude / (tilesX * 2)) * (axisYs[p].magnitude / (tilesY * 2)));
                for (int tile = 0; tile < tilesX * tilesY; tile++)
                {
                    for (int s = 0; s < 4; s++)
                    {
                        float u = (tile % tilesX + ((s % 2) + 0.5f) / 2f) / tilesX;
                        float v = (tile / tilesX + ((s / 2) + 0.5f) / 2f) / tilesY;
                        Vector3 pos = origins[p] + axisXs[p] * u + axisYs[p] * v;
                        packed[(tile * 4 + s) * 2] = new Vector4(pos.x, pos.y, pos.z, 0f);
                        packed[(tile * 4 + s) * 2 + 1] = new Vector4(area.x, area.y, area.z, 0f);
                    }
                }
                sampleBuffer.SetData(packed, 0, p * perPanel * 2, perPanel * 2);
            }
            // one dispatch per panel; the samples of all panels are in the buffer by now
            compute.SetInt("_VolSizeX", resX);
            compute.SetInt("_VolSizeY", resY);
            compute.SetInt("_VolSizeZ", resZ);
            compute.SetInt("_TileCountX", tilesX * panelCount);
            compute.SetInt("_TileCountY", tilesY);
            compute.SetInt("_WeightColumns", 16);
            compute.SetInt("_PanelCount", panelCount);
            compute.SetVectorArray("_VoxelCenters", centers);
            for (int p = 0; p < panelCount; p++)
            {
                Vector3 n = normals[p].normalized;
                compute.SetInt("_BakePanel", p);
                compute.SetVector("_BakeOrigin", new Vector4(origins[p].x, origins[p].y, origins[p].z, 0f));
                compute.SetVector("_BakeNormal", new Vector4(n.x, n.y, n.z, 0f));
                compute.SetBuffer(kWeightBake, "_PanelSamples", sampleBuffer);
                compute.SetTexture(kWeightBake, "_WeightsOut", liveWeights);
                compute.Dispatch(kWeightBake, Groups(tilesX * tilesY, 8), Groups(voxels, 8), 1);
            }
            if (!announced)
            {
                announced = true;
                Debug.Log("[LedGiCilboxStage] weights baked for " + panelCount + " panels");
            }
        }

        // What each panel's renderer shows, and the dimming of a material image (LedGi shaders read these).
        private void SetRenderers()
        {
            for (int i = 0; i < panelCount; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                int kind = kinds[i];
                Texture shown = video[i];
                if (kind != 0) shown = images[i];
                block.Clear();
                if (kind != 2 && mainProps[i] != null && mainProps[i].Length > 0)
                {
                    block.SetTexture(mainProps[i], shown);
                    if (kind == 0) block.SetVector(mainProps[i] + "_ST", new Vector4(1f, 1f, 0f, 0f));
                }
                block.SetTexture("_LedGiVideo", shown);
                block.SetVector("_LedGiVideoST", sts[i]);
                block.SetFloat("_LedGiVideoDim", kind != 0 ? 1f - gains[i] : 0f);
                r.SetPropertyBlock(block);
            }
        }
    }
}
