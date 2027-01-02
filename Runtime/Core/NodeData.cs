using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace TextureGen
{
    public enum TexOp
    {
        Constant,
        Ramp,
        Noise,
        Voronoi,
        Stones,
        Light,
        Blend,
        Remap,
        Warp,
        BlurH,
        BlurV,
        KuwaharaBuild,
        KuwaharaApply,
        Paint,
        Pack,
        Clouds,
        Dots,
        Normal,
    }

    /// <summary>How the Pack node writes its channels.</summary>
    public enum PackMode
    {
        /// <summary>The fields are the bytes of the channels.</summary>
        Color = 0,
        /// <summary>All three fields are normal components from -1 to 1.</summary>
        Normal = 1,
        /// <summary>Red is a tone. Green and blue are normal components, coded for an sRGB texture.</summary>
        ToneAndNormal = 2,
    }

    public enum NoiseMode
    {
        Fbm = 0,
        Ridged = 1,
        Billow = 2,
    }

    public enum BlendMode
    {
        /// <summary>lerp(a, b, amount * mask)</summary>
        Mix = 0,
        /// <summary>a + (b + bias) * amount * mask</summary>
        Add = 1,
        /// <summary>a * lerp(1, b, amount * mask)</summary>
        Multiply = 2,
        Min = 3,
        Max = 4,
    }

    /// <summary>
    /// One node of a compiled graph. The struct is blittable, so a Burst job can hold it by value.
    /// The meaning of the parameter slots depends on <see cref="op"/>. See TexGraph for each node.
    /// </summary>
    public unsafe struct NodeData
    {
        public TexOp op;
        public int width;
        public int height;

        [NativeDisableUnsafePtrRestriction] public float* in0;
        [NativeDisableUnsafePtrRestriction] public float* in1;
        [NativeDisableUnsafePtrRestriction] public float* in2;
        [NativeDisableUnsafePtrRestriction] public float* in3;
        [NativeDisableUnsafePtrRestriction] public float* out0;
        [NativeDisableUnsafePtrRestriction] public float* out1;
        [NativeDisableUnsafePtrRestriction] public float* out2;

        public float4 f0;
        public float4 f1;
        public float4 f2;
        public float4 f3;
        public int4 i0;
        public int4 i1;
    }
}
