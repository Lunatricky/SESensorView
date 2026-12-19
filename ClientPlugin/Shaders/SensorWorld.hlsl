Texture2D<float4> SceneTex : register(t0);
Texture2D<float> DepthTex : register(t1);

cbuffer WorldParams : register(b1)
{
    float2 InvResolution;
    float DimStrength;
    float EdgeStrength;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.UV = uv;
    o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    int3 coord = int3(i.Pos.xy, 0);
    float4 src = SceneTex.Load(coord);

    // Preserve very bright saturated emissives (e.g. glowing neon trails)
    float maxC = max(src.r, max(src.g, src.b));
    float minC = min(src.r, min(src.g, src.b));
    float chroma = maxC - minC;
    float luma = dot(src.rgb, float3(0.2126, 0.7152, 0.0722));

    // War Thunder Sensor View muted dark purplish-slate grade
    float3 muted = lerp(float3(luma, luma, luma), src.rgb, 0.14);
    muted *= float3(0.24, 0.22, 0.30);
    muted += float3(0.015, 0.014, 0.025);

    // Subtle depth-discontinuity edge contour for terrain/structure readability
    float dC = DepthTex.Load(coord);
    float dR = DepthTex.Load(int3(i.Pos.x + 1, i.Pos.y, 0));
    float dD = DepthTex.Load(int3(i.Pos.x, i.Pos.y + 1, 0));
    float edge = saturate((abs(dC - dR) + abs(dC - dD)) * 120.0) * EdgeStrength;
    muted += float3(0.08, 0.09, 0.13) * edge;

    // Keep saturated neon trails bright
    float trailMask = saturate((chroma - 0.38) * 3.5) * saturate((maxC - 0.55) * 3.0);
    float3 finalColor = lerp(muted, src.rgb * 1.15, trailMask);
    finalColor = lerp(src.rgb, finalColor, DimStrength);

    return float4(finalColor, src.a);
}
