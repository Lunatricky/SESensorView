using System;
using System.IO;
using System.Runtime.InteropServices;
using SESensorView.Core;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;
using Buffer = SharpDX.Direct3D11.Buffer;
using Matrix = VRageMath.Matrix;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace SESensorView.Rendering
{
    internal sealed class SensorShaderPass : ISensorShaderPass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WorldParams
        {
            public Vector2 InvResolution;
            public float DimStrength;
            public float EdgeStrength;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GridParams
        {
            public Matrix WorldViewProj;
            public Vector4 GridColor;
            public Vector4 Params; // x = xray, y = alpha, z = edgeGlow, w = 0
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CubeVertex
        {
            public Vector3 Position;
            public Vector3 Normal;
        }

        private string _assetFolder;
        private bool _initialized;
        private bool _failed;
        private bool _enabled;

        private VertexShader _worldVs;
        private PixelShader _worldPs;
        private VertexShader _gridVs;
        private PixelShader _gridPs;
        private InputLayout _cubeLayout;
        private Buffer _cubeVb;

        public bool IsActive => _enabled && !_failed && _initialized;

        public void SetAssetFolder(string folder)
        {
            _assetFolder = folder;
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
        }

        public void Render(IRtvBindable target)
        {
            Config cfg = Config.Current;
            if (_failed || !cfg.Enabled || !cfg.EnableSensorShader || target == null)
                return;

            try
            {
                if (!_initialized)
                {
                    if (!Initialize())
                        return;
                }

                MyRenderContext rc = MyRender11.RC;
                if (rc == null)
                    return;

                Vector2I size = target.Size;
                if (size.X <= 0 || size.Y <= 0)
                    return;

                IDepthStencil resolvedDepth = MyGBuffer.Main != null ? MyGBuffer.Main.ResolvedDepthStencil : null;
                if (resolvedDepth == null || resolvedDepth.SrvDepth == null)
                    return;

                // 1. Copy current rendered scene into a borrowed texture so we can sample it
                IBorrowedRtvTexture sceneCopy = MyManagers.RwTexturesPool.BorrowRtv("SensorView.SceneCopy", size.X, size.Y, ((target.Resource as Texture2D)?.Description.Format ?? Format.R8G8B8A8_UNorm));
                try
                {
                    rc.DeviceContext.CopyResource(target.Resource, sceneCopy.Resource);

                    // 2. Fullscreen muted dark War Thunder world pass
                    var worldConsts = new WorldParams
                    {
                        InvResolution = new Vector2(1f / size.X, 1f / size.Y),
                        DimStrength = 0.92f,
                        EdgeStrength = 0.55f
                    };
                    IConstantBuffer worldCb = rc.GetObjectCB(Marshal.SizeOf(typeof(WorldParams)));
                    MyMapping map = MyMapping.MapDiscard(rc, worldCb);
                    map.WriteAndPosition(ref worldConsts);
                    map.Unmap();

                    rc.SetRtv(target);
                    rc.SetViewport(0f, 0f, size.X, size.Y);
                    rc.SetBlendState(null);
                    rc.SetInputLayout(null);
                    rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
                    rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
                    rc.VertexShader.Set(_worldVs);
                    rc.PixelShader.Set(_worldPs);
                    rc.PixelShader.SetConstantBuffer(1, worldCb);
                    rc.DeviceContext.PixelShader.SetShaderResource(0, sceneCopy.Srv);
                    rc.DeviceContext.PixelShader.SetShaderResource(1, resolvedDepth.SrvDepth.Srv);
                    rc.Draw(3, 0);
                    rc.DeviceContext.PixelShader.SetShaderResource(0, null);
                    rc.DeviceContext.PixelShader.SetShaderResource(1, null);

                    // 3. Flat glowing team-colored grid highlight pass (depth-tested unless XRayMode is on)
                    GridRenderSnapshot[] grids = TrackManager.RenderSnapshots;
                    if (grids != null && grids.Length > 0 && _cubeVb != null)
                    {
                        Vector3D camPos = MyRender11.Environment.Matrices.CameraPosition;
                        Matrix vpAt0 = MyRender11.Environment.Matrices.ViewProjectionAt0;

                        rc.SetBlendState(MyBlendStateManager.BlendTransparent);
                        rc.SetInputLayout(_cubeLayout);
                        rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
                        rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
                        rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
                        rc.DeviceContext.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_cubeVb, Marshal.SizeOf(typeof(CubeVertex)), 0));
                        rc.VertexShader.Set(_gridVs);
                        rc.PixelShader.Set(_gridPs);
                        rc.DeviceContext.PixelShader.SetShaderResource(0, resolvedDepth.SrvDepth.Srv);

                        IConstantBuffer gridCb = rc.GetObjectCB(Marshal.SizeOf(typeof(GridParams)));
                        float xrayFlag = cfg.XRayMode ? 1.0f : 0.0f;

                        for (int i = 0; i < grids.Length; i++)
                        {
                            GridRenderSnapshot g = grids[i];
                            Vector3 relPos = (Vector3)(g.WorldMatrix.Translation - camPos);

                            Matrix scale = Matrix.CreateScale(g.HalfExtents * 2.0f);
                            Matrix rot = (Matrix)g.WorldMatrix.GetOrientation();
                            Matrix worldAt0 = scale * rot;
                            worldAt0.Translation = relPos;

                            var gp = new GridParams
                            {
                                WorldViewProj = worldAt0 * vpAt0,
                                GridColor = g.Color,
                                Params = new Vector4(xrayFlag, cfg.XRayMode ? 0.28f : 0.36f, 0.75f, 0f)
                            };

                            MyMapping gmap = MyMapping.MapDiscard(rc, gridCb);
                            gmap.WriteAndPosition(ref gp);
                            gmap.Unmap();

                            rc.VertexShader.SetConstantBuffer(1, gridCb);
                            rc.PixelShader.SetConstantBuffer(1, gridCb);
                            rc.Draw(36, 0);
                        }

                        rc.DeviceContext.PixelShader.SetShaderResource(0, null);
                    }

                    rc.SetBlendState(null);
                    rc.SetDepthStencilState(null);
                    rc.SetRasterizerState(null);
                    rc.SetRtvNull();
                }
                finally
                {
                    sceneCopy.Release();
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Error(ex, "SensorShaderPass.Render failed; disabling DX11 shader pass for this session (Phase 1 trails/telemetry remain active)");
            }
        }

        private bool Initialize()
        {
            try
            {
                SharpDX.Direct3D11.Device1 device = MyRender11.DeviceInstance;
                if (device == null)
                    return false;

                string worldSrc = LoadShaderSource("SensorWorld.hlsl", FallbackWorldHlsl);
                string gridSrc = LoadShaderSource("SensorGrid.hlsl", FallbackGridHlsl);

                using (CompilationResult wvs = ShaderBytecode.Compile(worldSrc, "VSMain", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult wps = ShaderBytecode.Compile(worldSrc, "PSMain", "ps_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult gvs = ShaderBytecode.Compile(gridSrc, "VSMain", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult gps = ShaderBytecode.Compile(gridSrc, "PSMain", "ps_5_0", ShaderFlags.OptimizationLevel3))
                {
                    _worldVs = new VertexShader(device, wvs.Bytecode);
                    _worldPs = new PixelShader(device, wps.Bytecode);
                    _gridVs = new VertexShader(device, gvs.Bytecode);
                    _gridPs = new PixelShader(device, gps.Bytecode);

                    var elements = new[]
                    {
                        new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                        new InputElement("NORMAL", 0, Format.R32G32B32_Float, 12, 0)
                    };
                    _cubeLayout = new InputLayout(device, gvs.Bytecode, elements);
                }

                CubeVertex[] verts = BuildUnitCube();
                _cubeVb = Buffer.Create(device, BindFlags.VertexBuffer, verts);

                _initialized = true;
                Log.Info("SensorShaderPass DX11 shaders compiled and initialized.");
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Error(ex, "SensorShaderPass.Initialize failed; falling back to Phase 1 overlays");
                return false;
            }
        }

        private string LoadShaderSource(string fileName, string fallback)
        {
            if (!string.IsNullOrEmpty(_assetFolder))
            {
                string path = Path.Combine(_assetFolder, fileName);
                if (File.Exists(path))
                    return File.ReadAllText(path);
            }
            return fallback;
        }

        private static CubeVertex[] BuildUnitCube()
        {
            // Unit cube centered at origin with side length 1.0 ([-0.5, +0.5]^3)
            var v = new CubeVertex[36];
            int idx = 0;
            Action<Vector3, Vector3, Vector3, Vector3, Vector3> addFace = (a, b, c, d, n) =>
            {
                v[idx++] = new CubeVertex { Position = a, Normal = n };
                v[idx++] = new CubeVertex { Position = b, Normal = n };
                v[idx++] = new CubeVertex { Position = c, Normal = n };
                v[idx++] = new CubeVertex { Position = a, Normal = n };
                v[idx++] = new CubeVertex { Position = c, Normal = n };
                v[idx++] = new CubeVertex { Position = d, Normal = n };
            };

            const float h = 0.5f;
            addFace(new Vector3(-h, -h,  h), new Vector3( h, -h,  h), new Vector3( h,  h,  h), new Vector3(-h,  h,  h), Vector3.UnitZ);
            addFace(new Vector3( h, -h, -h), new Vector3(-h, -h, -h), new Vector3(-h,  h, -h), new Vector3( h,  h, -h), -Vector3.UnitZ);
            addFace(new Vector3(-h,  h,  h), new Vector3( h,  h,  h), new Vector3( h,  h, -h), new Vector3(-h,  h, -h), Vector3.UnitY);
            addFace(new Vector3(-h, -h, -h), new Vector3( h, -h, -h), new Vector3( h, -h,  h), new Vector3(-h, -h,  h), -Vector3.UnitY);
            addFace(new Vector3( h, -h,  h), new Vector3( h, -h, -h), new Vector3( h,  h, -h), new Vector3( h,  h,  h), Vector3.UnitX);
            addFace(new Vector3(-h, -h, -h), new Vector3(-h, -h,  h), new Vector3(-h,  h,  h), new Vector3(-h,  h, -h), -Vector3.UnitX);
            return v;
        }

        public void Dispose()
        {
            _cubeVb?.Dispose(); _cubeVb = null;
            _cubeLayout?.Dispose(); _cubeLayout = null;
            _gridPs?.Dispose(); _gridPs = null;
            _gridVs?.Dispose(); _gridVs = null;
            _worldPs?.Dispose(); _worldPs = null;
            _worldVs?.Dispose(); _worldVs = null;
            _initialized = false;
        }

        private const string FallbackWorldHlsl = @"
Texture2D<float4> SceneTex : register(t0);
Texture2D<float> DepthTex : register(t1);
cbuffer WorldParams : register(b1) { float2 InvResolution; float DimStrength; float EdgeStrength; };
struct VSOut { float4 Pos : SV_Position; float2 UV : TEXCOORD0; };
VSOut VSMain(uint id : SV_VertexID) {
    VSOut o; float2 uv = float2((id << 1) & 2, id & 2);
    o.UV = uv; o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0); return o;
}
float4 PSMain(VSOut i) : SV_Target {
    int3 c = int3(i.Pos.xy, 0); float4 src = SceneTex.Load(c);
    float maxC = max(src.r, max(src.g, src.b)); float minC = min(src.r, min(src.g, src.b));
    float chroma = maxC - minC; float luma = dot(src.rgb, float3(0.2126, 0.7152, 0.0722));
    float3 muted = lerp(float3(luma, luma, luma), src.rgb, 0.14) * float3(0.24, 0.22, 0.30) + float3(0.015, 0.014, 0.025);
    float dC = DepthTex.Load(c); float dR = DepthTex.Load(int3(i.Pos.x+1, i.Pos.y, 0)); float dD = DepthTex.Load(int3(i.Pos.x, i.Pos.y+1, 0));
    muted += float3(0.08, 0.09, 0.13) * saturate((abs(dC-dR) + abs(dC-dD)) * 120.0) * EdgeStrength;
    float trailMask = saturate((chroma - 0.38) * 3.5) * saturate((maxC - 0.55) * 3.0);
    return float4(lerp(src.rgb, lerp(muted, src.rgb * 1.15, trailMask), DimStrength), src.a);
}";

        private const string FallbackGridHlsl = @"
Texture2D<float> DepthTex : register(t0);
cbuffer GridParams : register(b1) { row_major float4x4 WorldViewProj; float4 GridColor; float4 Params; };
struct VSIn { float3 Pos : POSITION; float3 Normal : NORMAL; };
struct VSOut { float4 Pos : SV_Position; float3 LocalPos : TEXCOORD0; float3 LocalNormal : TEXCOORD1; };
VSOut VSMain(VSIn v) { VSOut o; o.Pos = mul(float4(v.Pos, 1.0), WorldViewProj); o.LocalPos = v.Pos; o.LocalNormal = v.Normal; return o; }
float4 PSMain(VSOut i) : SV_Target {
    if (Params.x < 0.5) { float sd = DepthTex.Load(int3(i.Pos.xy, 0)); if (i.Pos.z < sd - 0.00015) discard; }
    float3 a = abs(i.LocalPos);
    float edge = saturate(step(0.46, max(a.y, a.z))*step(0.46, a.x) + step(0.46, max(a.x, a.z))*step(0.46, a.y) + step(0.46, max(a.x, a.y))*step(0.46, a.z));
    return float4(GridColor.rgb * (0.95 + edge * Params.z), saturate(Params.y + edge * 0.45));
}";
    }
}
