using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Gives the light of the LED panels to everything lit by light probes (avatars, dynamic props), whatever their shader.
/// Each frame the stage's L1 volume is added to the probes of the Adaptive Probe Volume: a compute shader writes
/// "baked probe + LED light" into the APV pool textures. The probes are the ones of the baked APV, so the scene needs one.
/// The light of a panel is not shadowed here (there is no shadow map for a probe), and moving the volume needs no rebake.
/// Needs <see cref="LedGiStage.VoxelLayout.Uniform"/>, and APV pool textures that can be written by a compute shader.
/// </summary>
[DefaultExecutionOrder(10)] // after LedGiStage has updated its volume
[DisallowMultipleComponent]
public sealed class LedGiApvLight : MonoBehaviour
{
    private const int SettleFrames = 120; // frames the APV cells need to finish loading
    private const int Group = 4;          // numthreads of the compute shader
    private const float Step = 0.5f;      // lattice of probes, it has to divide the smallest probe spacing of the APV

    // _APVRes<name> in the order of the pool textures. The first one is written as float, the others as unorm.
    private static readonly string[] PoolNames =
    {
        "L0_L1Rx", "L1G_L1Ry", "L1B_L1Rz", "L2_0", "L2_1", "L2_2", "L2_3",
    };

    [Tooltip("The stage whose light is written into the probes.")]
    public LedGiStage stage;
    [Tooltip("Compute shader with the Apply kernel (Shaders/LedGiApv.compute).")]
    public ComputeShader compute;
    [Tooltip("Gain on the amount of light the probes receive.")]
    [Min(0f)] public float gain = 1f;
    [Tooltip("Gain on the direction of that light: 0 lights the probes evenly, 1 keeps the direction of the panels.")]
    [Range(0f, 2f)] public float directionGain = 1f;
    [Tooltip("Sign of each axis of the probes' L1 term. Flip an axis if the light comes from the wrong side.")]
    public Vector3 l1Sign = Vector3.one;

    private RenderTexture[] baseCopies; // the baked pool, copied once
    private Texture copiedFrom;
    private int copied;
    private int stable;
    private bool warned;

#if UNITY_EDITOR
    // Add Component, and Reset in the component's menu: the stage next to it, and the package's compute shader.
    private void Reset()
    {
        stage = GetComponent<LedGiStage>();
        compute = LedGiPackage.LoadApvCompute();
    }
#endif

    private void OnDisable()
    {
        Restore();
    }

    private void Update()
    {
        if (compute == null || stage == null || !stage.isActiveAndEnabled) return;
        if (stage.voxelLayout != LedGiStage.VoxelLayout.Uniform)
        {
            Warn("LedGiApvLight needs the Uniform voxel layout of the stage.");
            return;
        }
        Texture shR = Shader.GetGlobalTexture("_LedGiShR");
        Texture pool = Shader.GetGlobalTexture("_APVResL0_L1Rx");
        // URP binds a tiny black texture until an APV is loaded
        if (shR == null || !(pool is RenderTexture) || pool.width <= 8) return;
        var l0 = (RenderTexture)pool;
        if (!l0.enableRandomWrite)
        {
            Warn("The APV pool texture cannot be written by a compute shader in this Unity version.");
            return;
        }

        if (baseCopies != null && pool != copiedFrom) Restore();
        if (baseCopies == null)
        {
            if (++stable < SettleFrames) return;
            Texture l2 = Shader.GetGlobalTexture("_APVResL2_0");
            baseCopies = new RenderTexture[l2 != null && l2.width == l0.width ? PoolNames.Length : 3];
            copiedFrom = pool;
            copied = 0;
        }
        if (copied < baseCopies.Length)
        {
            // One texture per frame: the copy of a whole pool in one frame is a long stall.
            Snapshot(copied);
            copied++;
            return;
        }
        Write(shR);
    }

    private void Snapshot(int index)
    {
        var source = (RenderTexture)Shader.GetGlobalTexture("_APVRes" + PoolNames[index]);
        var copy = new RenderTexture(source) { name = "LedGiApvBase" + PoolNames[index] };
        copy.Create();
        Graphics.CopyTexture(source, copy);
        baseCopies[index] = copy;
    }

    // Puts the baked values back (unless the pool was replaced since the copy) and drops the copies.
    private void Restore()
    {
        if (baseCopies == null) return;
        bool samePool = Shader.GetGlobalTexture("_APVResL0_L1Rx") == copiedFrom;
        for (int i = 0; i < baseCopies.Length; i++)
        {
            if (baseCopies[i] == null) continue;
            var pool = Shader.GetGlobalTexture("_APVRes" + PoolNames[i]);
            if (samePool && pool != null) Graphics.CopyTexture(baseCopies[i], pool);
            baseCopies[i].Release();
            Destroy(baseCopies[i]);
        }
        baseCopies = null;
        stable = 0;
    }

    private void Write(Texture shR)
    {
        Vector3 min = stage.volumeMin;
        Vector3 size = stage.volumeSize;
        Vector3Int res = stage.VoxelResolution;
        int slots = Mathf.Max(1, stage.CountVolumeSlots());
        int own = stage.ShadowSlots;
        int kernel = compute.FindKernel("Apply");
        if (baseCopies.Length == PoolNames.Length) compute.EnableKeyword("PROBE_VOLUMES_L2");
        else compute.DisableKeyword("PROBE_VOLUMES_L2");
        for (int i = 0; i < baseCopies.Length; i++)
        {
            compute.SetTexture(kernel, "_Base_" + PoolNames[i], baseCopies[i]);
            compute.SetTexture(kernel, "_Out_" + PoolNames[i], Shader.GetGlobalTexture("_APVRes" + PoolNames[i]));
        }
        compute.SetTexture(kernel, "_LedShR", shR);
        compute.SetTexture(kernel, "_LedShG", Shader.GetGlobalTexture("_LedGiShG"));
        compute.SetTexture(kernel, "_LedShB", Shader.GetGlobalTexture("_LedGiShB"));
        compute.SetVector("_LedVolMin", min);
        compute.SetVector("_LedVolSize", size);
        compute.SetVector("_LedRes", new Vector4(res.x, res.y, res.z, slots));
        // Panels with a shadow map have a slot each. The others share two slots: the second is read in front of all of them.
        compute.SetVector("_LedSlots", new Vector4(own, slots > own ? own + 1 : -1, 0f, 0f));
        compute.SetVector("_LedGain", new Vector4(gain, directionGain, 0f, 0f));
        compute.SetVector("_L1Sign", new Vector4(l1Sign.x, l1Sign.y, l1Sign.z, 0f));
        int nx = Mathf.CeilToInt(size.x / Step) + 1;
        int ny = Mathf.CeilToInt(size.y / Step) + 1;
        int nz = Mathf.CeilToInt(size.z / Step) + 1;
        compute.SetVector("_LatticeMin", min);
        compute.SetFloat("_LatticeStep", Step);
        compute.SetInts("_LatticeCount", nx, ny, nz);
        compute.Dispatch(kernel, (nx + Group - 1) / Group, (ny + Group - 1) / Group, (nz + Group - 1) / Group);
    }

    private void Warn(string message)
    {
        if (warned) return;
        warned = true;
        Debug.LogWarning(message, this);
    }
}
