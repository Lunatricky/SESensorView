Texture2D<float> DepthTex : register(t0);

cbuffer GridParams : register(b1)
{
    row_major float4x4 WorldViewProj;
    float4 GridColor;
    float4 Params; // x = xray (0 or 1), y = alpha, z = edgeGlow, w = unused
};

struct VSIn
{
    float3 Pos : POSITION;
    float3 Normal : NORMAL;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float3 LocalPos : TEXCOORD0;
    float3 LocalNormal : TEXCOORD1;
};

VSOut VSMain(VSIn v)
{
    VSOut o;
    o.Pos = mul(float4(v.Pos, 1.0), WorldViewProj);
    o.LocalPos = v.Pos;
    o.LocalNormal = v.Normal;
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    // Depth occlusion against SE reverse-Z depth buffer (near = 1.0, far = 0.0)
    if (Params.x < 0.5)
    {
        float sceneDepth = DepthTex.Load(int3(i.Pos.xy, 0));
        // Allow small bias so the grid surface itself passes depth test over its own geometry
        if (i.Pos.z < sceneDepth - 0.00015)
            discard;
    }

    // Crisp War Thunder-style flat glowing fill with brighter OBB edges
    float3 a = abs(i.LocalPos);
    float edgeX = step(0.46, max(a.y, a.z)) * step(0.46, a.x);
    float edgeY = step(0.46, max(a.x, a.z)) * step(0.46, a.y);
    float edgeZ = step(0.46, max(a.x, a.y)) * step(0.46, a.z);
    float edge = saturate(edgeX + edgeY + edgeZ);

    float3 col = GridColor.rgb * (0.95 + edge * Params.z);
    float alpha = saturate(Params.y + edge * 0.45);
    return float4(col, alpha);
}
