Texture2D<float> DepthTex : register(t0);

cbuffer HeatmapParams : register(b1)
{
    row_major float4x4 ViewProjAt0;
    float4 Params; // x = xray, y = surfaceAlpha, z = internalAlpha, w = edgeGlow
};

struct VSIn
{
    float3 Pos : POSITION;
    float3 Normal : NORMAL;
    float4 Row0 : TEXCOORD0;
    float4 Row1 : TEXCOORD1;
    float4 Row2 : TEXCOORD2;
    float4 Color : TEXCOORD3;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float3 LocalPos : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float4 Color : TEXCOORD2;
};

VSOut VSMain(VSIn v)
{
    VSOut o;
    float4 lp = float4(v.Pos, 1.0);
    float3 worldRel = float3(dot(lp, v.Row0), dot(lp, v.Row1), dot(lp, v.Row2));
    o.Pos = mul(float4(worldRel, 1.0), ViewProjAt0);
    o.LocalPos = v.Pos;
    o.WorldNormal = normalize(float3(dot(v.Normal, v.Row0.xyz), dot(v.Normal, v.Row1.xyz), dot(v.Normal, v.Row2.xyz)));
    o.Color = v.Color;
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    float3 a = abs(i.LocalPos);
    float edge = saturate(
        step(0.44, max(a.y, a.z)) * step(0.44, a.x) +
        step(0.44, max(a.x, a.z)) * step(0.44, a.y) +
        step(0.44, max(a.x, a.y)) * step(0.44, a.z));

    float3 L = normalize(float3(0.35, 0.85, 0.40));
    float shade = lerp(0.72, 1.12, dot(normalize(i.WorldNormal), L) * 0.5 + 0.5);

    float alphaScale = Params.y;
    float glowBoost = 1.0;

    if (Params.x < 0.5)
    {
        float sceneDepth = DepthTex.Load(int3(i.Pos.xy, 0));
        // SE reverse-Z: if behind hull/terrain, render softer translucent internal penetration glow
        if (i.Pos.z < sceneDepth - 0.00035)
        {
            alphaScale = Params.z;
            glowBoost = 0.85;
        }
    }

    float3 col = i.Color.rgb * (shade + edge * Params.w) * glowBoost;
    float alpha = saturate(i.Color.a * alphaScale + edge * (alphaScale * 0.45));
    return float4(col, alpha);
}
