Texture2D<float> DepthTex : register(t0);

cbuffer MeshParams : register(b1)
{
    row_major float4x4 WorldAt0;
    row_major float4x4 ViewProjAt0;
    float4 GridColor;
    float4 Params; // x = xray, y = alpha, z = rimStrength, w = 0
};

struct VSInStandard
{
    float4 PackedPos : POSITION;
    uint2 PackedNormal : NORMAL;
};

struct VSInCubeInstanced
{
    float4 PackedPos : POSITION;
    uint2 PackedNormal : NORMAL;
    float4 CubeTransform : TEXCOORD0;
};

struct VSInGenericInstanced
{
    float4 PackedPos : POSITION;
    uint2 PackedNormal : NORMAL;
    float4 Row0 : TEXCOORD0;
    float4 Row1 : TEXCOORD1;
    float4 Row2 : TEXCOORD2;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float3 WorldNormal : TEXCOORD0;
    float3 ViewRelPos : TEXCOORD1;
};

static const float3 PACKED_DIR[6] = {
    float3(0.0, 0.0, -1.0),
    float3(0.0, 0.0,  1.0),
    float3(-1.0, 0.0, 0.0),
    float3( 1.0, 0.0, 0.0),
    float3(0.0,  1.0, 0.0),
    float3(0.0, -1.0, 0.0)
};

float4 UnpackPositionAndScale(float4 p)
{
    return float4(p.xyz * p.w, 1.0);
}

float3 UnpackNormal(uint2 p)
{
    float zsign = -1.0;
    if (p.x > 32767u)
    {
        zsign = 1.0;
        p.x &= 32767u;
    }
    float3 n = float3(((float)p.x) / 32767.0, ((float)p.y) / 32767.0, 0.0);
    n.xy = 2.0 * n.xy - 1.0;
    n.z = zsign * sqrt(saturate(1.0 - dot(n.xy, n.xy)));
    return n;
}

VSOut TransformToOut(float4 localPos, float3 localNormal)
{
    VSOut o;
    float4 worldRel = mul(localPos, WorldAt0);
    o.Pos = mul(worldRel, ViewProjAt0);
    o.ViewRelPos = worldRel.xyz;
    o.WorldNormal = mul(localNormal, (float3x3)WorldAt0);
    return o;
}

VSOut VSMainStandard(VSInStandard v)
{
    return TransformToOut(UnpackPositionAndScale(v.PackedPos), UnpackNormal(v.PackedNormal));
}

VSOut VSMainCubeInstanced(VSInCubeInstanced v)
{
    float4 localPos = UnpackPositionAndScale(v.PackedPos);
    float3 localNormal = UnpackNormal(v.PackedNormal);

    uint idx = (uint)round(v.CubeTransform.w);
    uint fi = min(idx / 6u, 5u);
    uint ui = min(idx - fi * 6u, 5u);
    float3 fwd = PACKED_DIR[fi];
    float3 up = PACKED_DIR[ui];
    float3 right = cross(up, -fwd);

    float3 instPos = localPos.x * right + localPos.y * up + localPos.z * (-fwd) + v.CubeTransform.xyz;
    float3 instNormal = localNormal.x * right + localNormal.y * up + localNormal.z * (-fwd);
    return TransformToOut(float4(instPos, 1.0), instNormal);
}

VSOut VSMainGenericInstanced(VSInGenericInstanced v)
{
    float4 localPos = UnpackPositionAndScale(v.PackedPos);
    float3 localNormal = UnpackNormal(v.PackedNormal);

    float3 instPos = float3(
        dot(localPos, v.Row0),
        dot(localPos, v.Row1),
        dot(localPos, v.Row2));
    float3 instNormal = float3(
        dot(localNormal, v.Row0.xyz),
        dot(localNormal, v.Row1.xyz),
        dot(localNormal, v.Row2.xyz));
    return TransformToOut(float4(instPos, 1.0), instNormal);
}

float4 PSMain(VSOut i) : SV_Target
{
    if (Params.x < 0.5)
    {
        float sceneDepth = DepthTex.Load(int3(i.Pos.xy, 0));
        // SE uses reverse-Z (near=1, far=0); bias prevents self-occlusion against the grid's own GBuffer depth
        if (i.Pos.z < sceneDepth - 0.00035)
            discard;
    }

    float3 N = normalize(i.WorldNormal);
    float3 V = normalize(-i.ViewRelPos);
    float ndotv = saturate(abs(dot(N, V)));

    float3 L = normalize(float3(0.35, 0.82, 0.45));
    float ndotl = dot(N, L) * 0.5 + 0.5;
    float camLight = lerp(0.55, 1.0, ndotv);
    float diffuse = lerp(0.38, 1.02, ndotl * 0.65 + camLight * 0.35);
    float rim = pow(1.0 - ndotv, 2.2) * Params.z;

    float3 col = GridColor.rgb * (diffuse + rim * 0.85) + float3(0.12, 0.12, 0.14) * rim;
    return float4(col, saturate(Params.y + rim * 0.15));
}
