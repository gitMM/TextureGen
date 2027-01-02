namespace TextureGen
{
    /// <summary>General groups of nodes that many recipes use.</summary>
    public static class TexPatterns
    {
        /// <summary>
        /// Shade of a hard stone surface, in [-1, 1]. The surface is a height field: a straight chamfer at the
        /// stone edge, a top of flat tilted facets with hard creases, and fine relief. Light from the top left.
        /// </summary>
        /// <param name="ramp">Distance into the stone divided by the chamfer width (0 at the edge).</param>
        /// <param name="bevel">Chamfer width in UV units.</param>
        /// <param name="plane">Facet planes (VoronoiResult.Plane).</param>
        /// <param name="facetSlope">Slope of the facets relative to the chamfer slope.</param>
        /// <param name="rough">Height of the fine relief relative to the chamfer height.</param>
        public static Field HardStoneShade(TexGraph g, Field ramp, float bevel, Field plane, float facetSlope, float rough, int roughPeriod) =>
            HardStoneShade(g, ramp, bevel, plane, facetSlope, rough, roughPeriod, out _);

        /// <summary>The same shade, and the height field that it comes from. The height goes from 0 to approximately 1.25.</summary>
        public static Field HardStoneShade(TexGraph g, Field ramp, float bevel, Field plane, float facetSlope, float rough, int roughPeriod,
            out Field height)
        {
            Field top = g.Add(g.Constant(1.25f), plane, facetSlope / bevel);
            height = g.Min(ramp, top);
            height = g.Add(height, g.Remap(g.Noise(roughPeriod, 3, 0.65f), 0.3f, 0.7f, -rough, rough));
            return g.Remap(g.Light(height, 60f, bevel), -1f, 1f, -1f, 1f);
        }
    }
}
