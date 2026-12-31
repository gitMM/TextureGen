namespace TextureGen
{
    /// <summary>Integer hashes. The results are the same on all machines.</summary>
    public static class TexHash
    {
        public static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352dU;
            x ^= x >> 15;
            x *= 0x846ca68bU;
            x ^= x >> 16;
            return x;
        }

        public static uint Hash(int x, int y, uint seed)
        {
            return Hash((uint)x * 0x9E3779B1U ^ Hash((uint)y * 0x85EBCA77U ^ seed));
        }

        public static float Float01(uint h)
        {
            return (h >> 8) * (1f / 16777216f);
        }

        public static int Mod(int a, int n)
        {
            int r = a % n;
            return r < 0 ? r + n : r;
        }
    }

    /// <summary>Small sequential random generator for layout code in kernels.</summary>
    public struct TexRng
    {
        uint state;

        public TexRng(uint seed)
        {
            state = TexHash.Hash(seed ^ 0xA511E9B3U);
        }

        public uint NextUInt()
        {
            state += 0x9E3779B9U;
            return TexHash.Hash(state);
        }

        /// <summary>Returns a value in [0, 1).</summary>
        public float Next()
        {
            return TexHash.Float01(NextUInt());
        }

        public float Range(float a, float b)
        {
            return a + (b - a) * Next();
        }

        /// <summary>Returns a value in [-1, 1).</summary>
        public float Signed()
        {
            return Next() * 2f - 1f;
        }
    }
}
