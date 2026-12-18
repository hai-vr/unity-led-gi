using UnityEngine;

/// <summary>Where the package's own assets are.</summary>
public static class LedGiPackage
{
    public const string Name = "com.yothuba3.led-gi";
    public const string Root = "Packages/" + Name;
    public const string ComputePath = Root + "/Shaders/LedGi.compute";
    public const string ApvComputePath = Root + "/Shaders/LedGiApv.compute";

#if UNITY_EDITOR
    /// <summary>The compute shader every LedGiStage and LedGiBars needs (editor only).</summary>
    public static ComputeShader LoadCompute()
    {
        return UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
    }

    /// <summary>The compute shader LedGiApvLight needs (editor only).</summary>
    public static ComputeShader LoadApvCompute()
    {
        return UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(ApvComputePath);
    }
#endif
}
