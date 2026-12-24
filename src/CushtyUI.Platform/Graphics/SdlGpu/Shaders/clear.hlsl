// Clears a scissored region of a layer texture to premultiplied transparent black without blending.

#ifdef VERTEX

float4 vs_main(uint vi : SV_VertexID) : SV_Position {
    float2 p = float2(float((vi << 1u) & 2u), float(vi & 2u));
    return float4(p * 2.0 - 1.0, 0.0, 1.0);
}

#endif // VERTEX

#ifdef FRAGMENT

float4 fs_main() : SV_Target0 {
    return float4(0.0, 0.0, 0.0, 0.0);
}

#endif // FRAGMENT
