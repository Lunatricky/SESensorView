using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SESensorView.Core;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render.Scene;
using VRage.Render11.Common;
using VRage.Render11.GeometryStage2.Instancing;
using VRage.Render11.GeometryStage2.Model;
using VRage.Render11.GeometryStage2.Model.Preprocess;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRage.Render11.Scene.Components;
using VRageMath;
using VRageRender;
using VRageRender.Import;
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
        private struct MeshParams
        {
            public Matrix WorldAt0;
            public Matrix ViewProjAt0;
            public Vector4 GridColor;
            public Vector4 Params; // x = xray, y = alpha, z = rimStrength, w = 0
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HeatmapParams
        {
            public Matrix ViewProjAt0;
            public Vector4 Params; // x = xray, y = surfaceAlpha, z = internalAlpha, w = edgeGlow
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HeatmapInstance
        {
            public Vector4 Row0;
            public Vector4 Row1;
            public Vector4 Row2;
            public Vector4 Color;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CubeVertex
        {
            public Vector3 Position;
            public Vector3 Normal;
        }

        private const int MaxActorDepth = 16;
        private const int MaxActorsPerGrid = 65536;

        private string _assetFolder;
        private bool _initialized;
        private bool _failed;
        private bool _enabled;
        private bool _meshFailed;
        private bool _heatmapFailed;

        private VertexShader _worldVs;
        private PixelShader _worldPs;
        private VertexShader _gridVs;
        private PixelShader _gridPs;
        private InputLayout _cubeLayout;
        private Buffer _cubeVb;

        private VertexShader _meshStdVs;
        private VertexShader _meshCubeInstVs;
        private VertexShader _meshGenInstVs;
        private PixelShader _meshPs;
        private InputLayout _meshStdLayout;
        private InputLayout _meshCubeInstLayout;
        private InputLayout _meshGenInstLayout;
        private DepthStencilState _meshDepthState;

        private VertexShader _heatmapVs;
        private PixelShader _heatmapPs;
        private InputLayout _heatmapLayout;
        private Buffer _heatmapInstVb;
        private int _heatmapInstCapacity;
        private HeatmapInstance[] _heatmapCpuScratch = new HeatmapInstance[256];

        private Texture2D _meshDepthTex;
        private DepthStencilView _meshDepthDsv;
        private int _meshDepthWidth;
        private int _meshDepthHeight;

        private readonly Stack<MyActor> _actorStack = new Stack<MyActor>(128);
        private readonly Stack<int> _depthStack = new Stack<int>(128);
        private readonly HashSet<MyActor> _visitedActors = new HashSet<MyActor>();
        private readonly List<GridRenderSnapshot> _fallbackObbGrids = new List<GridRenderSnapshot>(32);
        private int _boundVsMode; // 0 = none, 1 = std, 2 = cubeInst, 3 = genInst
        private bool _loggedLargeGridOnce;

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

                    // 3. Glowing team-colored grid highlight pass (3D block silhouettes with OBB fallback)
                    GridRenderSnapshot[] grids = TrackManager.RenderSnapshots;
                    if (grids != null && grids.Length > 0)
                    {
                        Vector3D camPos = MyRender11.Environment.Matrices.CameraPosition;
                        Matrix vpAt0 = MyRender11.Environment.Matrices.ViewProjectionAt0;
                        float xrayFlag = cfg.XRayMode ? 1.0f : 0.0f;

                        _fallbackObbGrids.Clear();

                        bool tryMeshes = cfg.UseMeshSilhouettes && !_meshFailed && _meshStdVs != null && _meshPs != null && EnsureMeshDepthTarget(size.X, size.Y);
                        if (tryMeshes)
                        {
                            RenderMeshSilhouettes(rc, target, resolvedDepth, grids, camPos, vpAt0, xrayFlag, cfg.XRayMode);
                        }
                        else
                        {
                            for (int i = 0; i < grids.Length; i++)
                                _fallbackObbGrids.Add(grids[i]);
                        }

                        if (_fallbackObbGrids.Count > 0 && _cubeVb != null)
                        {
                            RenderFallbackObbBoxes(rc, target, resolvedDepth, _fallbackObbGrids, camPos, vpAt0, xrayFlag, cfg.XRayMode);
                        }
                    }

                    // 4. Post-hit 3D damage & destruction heatmap overlay (instanced unit cubes)
                    if (cfg.ShowDamageHeatmap && !_heatmapFailed && _heatmapVs != null && _heatmapPs != null && _cubeVb != null)
                    {
                        HeatmapBoxSnapshot[] heatBoxes = DamageHeatmapManager.RenderSnapshots;
                        if (heatBoxes != null && heatBoxes.Length > 0)
                        {
                            Vector3D camPos = MyRender11.Environment.Matrices.CameraPosition;
                            Matrix vpAt0 = MyRender11.Environment.Matrices.ViewProjectionAt0;
                            RenderDamageHeatmap(rc, target, resolvedDepth, heatBoxes, camPos, vpAt0, cfg.XRayMode);
                        }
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

        private void RenderMeshSilhouettes(
            MyRenderContext rc,
            IRtvBindable target,
            IDepthStencil resolvedDepth,
            GridRenderSnapshot[] grids,
            Vector3D camPos,
            Matrix vpAt0,
            float xrayFlag,
            bool xrayMode)
        {
            try
            {
                DeviceContext ctx = rc.DeviceContext;
                ctx.ClearDepthStencilView(_meshDepthDsv, DepthStencilClearFlags.Depth, 0f, 0);
                ctx.OutputMerger.SetTargets(_meshDepthDsv, target.Rtv);
                ctx.OutputMerger.SetDepthStencilState(_meshDepthState, 0);

                rc.SetBlendState(MyBlendStateManager.BlendTransparent);
                rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
                rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
                rc.PixelShader.Set(_meshPs);
                ctx.PixelShader.SetShaderResource(0, resolvedDepth.SrvDepth.Srv);

                IConstantBuffer meshCb = rc.GetObjectCB(Marshal.SizeOf(typeof(MeshParams)));
                rc.VertexShader.SetConstantBuffer(1, meshCb);
                rc.PixelShader.SetConstantBuffer(1, meshCb);
                _boundVsMode = 0;
                float alpha = xrayMode ? 0.80f : 0.92f;
                float rimStrength = xrayMode ? 0.85f : 0.70f;

                for (int i = 0; i < grids.Length; i++)
                {
                    GridRenderSnapshot g = grids[i];
                    uint[] roIds = g.RenderObjectIds;
                    if (roIds == null || roIds.Length == 0)
                    {
                        _fallbackObbGrids.Add(g);
                        continue;
                    }

                    int drawCount = DrawGridActors(rc, ctx, meshCb, roIds, camPos, vpAt0, g.Color, xrayFlag, alpha, rimStrength);
                    if (drawCount == 0)
                    {
                        _fallbackObbGrids.Add(g);
                    }
                }

                ctx.PixelShader.SetShaderResource(0, null);
                ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(null, 0, 0));
                ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(null, 0, 0));
                ctx.InputAssembler.SetVertexBuffers(2, new VertexBufferBinding(null, 0, 0));
                ctx.InputAssembler.SetIndexBuffer(null, Format.R16_UInt, 0);
                rc.SetRtv(target);
            }
            catch (Exception ex)
            {
                _meshFailed = true;
                Log.Error(ex, "SensorShaderPass.RenderMeshSilhouettes failed; falling back to OBB bounding boxes");
                _fallbackObbGrids.Clear();
                for (int i = 0; i < grids.Length; i++)
                    _fallbackObbGrids.Add(grids[i]);
                rc.SetRtv(target);
            }
        }

        private int DrawGridActors(
            MyRenderContext rc,
            DeviceContext ctx,
            IConstantBuffer meshCb,
            uint[] roIds,
            Vector3D camPos,
            Matrix vpAt0,
            Vector4 gridColor,
            float xrayFlag,
            float alpha,
            float rimStrength)
        {
            _actorStack.Clear();
            _depthStack.Clear();
            _visitedActors.Clear();

            for (int r = 0; r < roIds.Length; r++)
            {
                uint id = roIds[r];
                if (id == uint.MaxValue)
                    continue;

                MyActor root = MyIDTracker<MyActor>.FindByID(id);
                if (root != null && !root.IsDestroyed && _visitedActors.Add(root))
                {
                    _actorStack.Push(root);
                    _depthStack.Push(0);
                }
            }

            int draws = 0;
            int processed = 0;

            while (_actorStack.Count > 0 && processed < MaxActorsPerGrid)
            {
                MyActor actor = _actorStack.Pop();
                int depth = _depthStack.Pop();
                processed++;

                if (actor == null || actor.IsDestroyed)
                    continue;

                if (actor.IsVisible)
                {
                    // Path A: GeometryStage2 (MyInstanceComponent)
                    MyInstanceComponent instComp = actor.GetComponent<MyInstanceComponent>();
                    if (instComp != null)
                    {
                        draws += DrawInstanceComponent(rc, ctx, meshCb, actor, instComp, camPos, vpAt0, gridColor, xrayFlag, alpha, rimStrength);
                    }

                    // Path B: Old pipeline & instanced cubes (MyRenderableComponent)
                    MyRenderableComponent rendComp = actor.GetComponent<MyRenderableComponent>();
                    if (rendComp != null)
                    {
                        draws += DrawRenderableComponent(rc, ctx, meshCb, actor, rendComp, camPos, vpAt0, gridColor, xrayFlag, alpha, rimStrength);
                    }
                }

                if (depth < MaxActorDepth)
                {
                    var children = actor.Children;
                    int childCount = children.Count;
                    for (int c = 0; c < childCount; c++)
                    {
                        MyActor child = children[c] as MyActor;
                        if (child != null && !child.IsDestroyed && _visitedActors.Add(child))
                        {
                            _actorStack.Push(child);
                            _depthStack.Push(depth + 1);
                        }
                    }
                }
            }

            if (!_loggedLargeGridOnce && processed > 4096)
            {
                _loggedLargeGridOnce = true;
                Log.Info("Large grid silhouette pass: roIds=" + roIds.Length + ", actors=" + processed + ", draws=" + draws);
            }

            return draws;
        }

        private int DrawInstanceComponent(
            MyRenderContext rc,
            DeviceContext ctx,
            IConstantBuffer meshCb,
            MyActor actor,
            MyInstanceComponent instComp,
            Vector3D camPos,
            Matrix vpAt0,
            Vector4 gridColor,
            float xrayFlag,
            float alpha,
            float rimStrength)
        {
            MyLod lod = instComp.GetHighlightLod();
            if (lod == null)
                return 0;

            IIndexBuffer ib = lod.IB;
            IVertexBuffer vb0 = lod.VB0;
            IVertexBuffer vb1 = lod.VB1;
            if (ib == null || vb0 == null || vb1 == null || ib.ElementCount <= 0 || vb0.ElementCount <= 0 || vb1.ElementCount <= 0)
                return 0;

            int stride0 = vb0.ByteSize / vb0.ElementCount;
            int stride1 = vb1.ByteSize / vb1.ElementCount;
            if (stride0 < 8 || stride1 < 4)
                return 0;

            Matrix worldAt0 = BuildWorldAt0(actor.WorldMatrix, camPos);
            WriteMeshConstants(rc, meshCb, worldAt0, vpAt0, gridColor, xrayFlag, alpha, rimStrength);

            MyPreprocessedParts preprocessed = lod.PreprocessedParts;
            if (preprocessed != null && preprocessed.GBufferParts != null)
            {
                List<MyPreprocessedPart> parts = preprocessed.GBufferParts;
                int partCount = parts.Count;
                if (partCount == 0)
                    return 0;

                BindStandardMeshPipeline(rc, ctx);
                ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vb0.Buffer, stride0, 0));
                ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(vb1.Buffer, stride1, 0));
                ctx.InputAssembler.SetIndexBuffer(ib.Buffer, ib.Format == MyIndexBufferFormat.UShort ? Format.R16_UInt : Format.R32_UInt, 0);

                int draws = 0;
                for (int p = 0; p < partCount; p++)
                {
                    MyPreprocessedPart part = parts[p];
                    if (part.IndicesCount <= 0)
                        continue;

                    if (IsGlassOrTransparentTechnique(part.Material.Technique))
                        continue;

                    ctx.DrawIndexed(part.IndicesCount, part.IndexStart, 0);
                    draws++;
                }
                return draws;
            }

            BindStandardMeshPipeline(rc, ctx);
            ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vb0.Buffer, stride0, 0));
            ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(vb1.Buffer, stride1, 0));
            ctx.InputAssembler.SetIndexBuffer(ib.Buffer, ib.Format == MyIndexBufferFormat.UShort ? Format.R16_UInt : Format.R32_UInt, 0);
            ctx.DrawIndexed(ib.ElementCount, 0, 0);
            return 1;
        }

        private int DrawRenderableComponent(
            MyRenderContext rc,
            DeviceContext ctx,
            IConstantBuffer meshCb,
            MyActor actor,
            MyRenderableComponent rendComp,
            Vector3D camPos,
            Matrix vpAt0,
            Vector4 gridColor,
            float xrayFlag,
            float alpha,
            float rimStrength)
        {
            MyRenderLod[] lods = rendComp.Lods;
            if (lods == null || lods.Length == 0)
                return DrawRenderableDirectLod0(rc, ctx, meshCb, actor, rendComp, camPos, vpAt0, gridColor, xrayFlag, alpha, rimStrength);

            int lodIdx = rendComp.CurrentLod;
            if (lodIdx < 0 || lodIdx >= lods.Length)
                lodIdx = 0;

            MyRenderLod lod = lods[lodIdx];
            if (lod == null || lod.RenderableProxies == null)
            {
                lod = lods[0];
                if (lod == null || lod.RenderableProxies == null)
                    return 0;
            }

            int draws = 0;
            MyRenderableProxy[] proxies = lod.RenderableProxies;
            for (int p = 0; p < proxies.Length; p++)
            {
                MyRenderableProxy proxy = proxies[p];
                if (proxy == null || proxy.Mesh == LodMeshId.NULL)
                    continue;

                if (proxy.TransparentTechnique || IsGlassOrTransparentTechnique(proxy.Technique))
                    continue;

                MyDrawSubmesh sub = proxy.DrawSubmesh;
                if (sub.IndexCount <= 0)
                    continue;

                MyMeshBuffers bufs = proxy.Mesh.Buffers;
                IIndexBuffer ib = bufs.IB;
                IVertexBuffer vb0 = bufs.VB0;
                IVertexBuffer vb1 = bufs.VB1;
                if (ib == null || vb0 == null || vb1 == null || vb0.ElementCount <= 0 || vb1.ElementCount <= 0)
                    continue;

                int stride0 = vb0.ByteSize / vb0.ElementCount;
                int stride1 = vb1.ByteSize / vb1.ElementCount;
                if (stride0 < 8 || stride1 < 4)
                    continue;

                Matrix worldAt0 = BuildWorldAt0(actor.WorldMatrix, camPos);
                WriteMeshConstants(rc, meshCb, worldAt0, vpAt0, gridColor, xrayFlag, alpha, rimStrength);

                ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vb0.Buffer, stride0, 0));
                ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(vb1.Buffer, stride1, 0));
                ctx.InputAssembler.SetIndexBuffer(ib.Buffer, ib.Format == MyIndexBufferFormat.UShort ? Format.R16_UInt : Format.R32_UInt, 0);

                if (proxy.InstancingEnabled && proxy.Instancing != InstancingId.NULL && proxy.InstanceCount > 0)
                {
                    int instIndex = proxy.Instancing.Index;
                    if (instIndex < 0 || MyInstancing.Data == null || instIndex >= MyInstancing.Data.Length)
                        continue;

                    IVertexBuffer instVb = MyInstancing.Data[instIndex].VB;
                    if (instVb == null || instVb.ElementCount <= 0)
                        continue;

                    int instStride = instVb.ByteSize / instVb.ElementCount;
                    if (instStride == 64 && _meshCubeInstVs != null && _meshCubeInstLayout != null)
                    {
                        BindCubeInstancedPipeline(rc, ctx);
                        ctx.InputAssembler.SetVertexBuffers(2, new VertexBufferBinding(instVb.Buffer, instStride, 0));
                        ctx.DrawIndexedInstanced(sub.IndexCount, proxy.InstanceCount, sub.StartIndex, sub.BaseVertex, proxy.StartInstance);
                        draws++;
                    }
                    else if (instStride == 32 && _meshGenInstVs != null && _meshGenInstLayout != null)
                    {
                        BindGenericInstancedPipeline(rc, ctx);
                        ctx.InputAssembler.SetVertexBuffers(2, new VertexBufferBinding(instVb.Buffer, instStride, 0));
                        ctx.DrawIndexedInstanced(sub.IndexCount, proxy.InstanceCount, sub.StartIndex, sub.BaseVertex, proxy.StartInstance);
                        draws++;
                    }
                }
                else
                {
                    BindStandardMeshPipeline(rc, ctx);
                    ctx.DrawIndexed(sub.IndexCount, sub.StartIndex, sub.BaseVertex);
                    draws++;
                }
            }

            return draws;
        }

        private static Matrix BuildWorldAt0(MatrixD worldMatrix, Vector3D camPos)
        {
            Matrix m = (Matrix)worldMatrix;
            m.Translation = (Vector3)(worldMatrix.Translation - camPos);
            return m;
        }

        private static void WriteMeshConstants(
            MyRenderContext rc,
            IConstantBuffer meshCb,
            Matrix worldAt0,
            Matrix vpAt0,
            Vector4 gridColor,
            float xrayFlag,
            float alpha,
            float rimStrength)
        {
            var mp = new MeshParams
            {
                WorldAt0 = worldAt0,
                ViewProjAt0 = vpAt0,
                GridColor = gridColor,
                Params = new Vector4(xrayFlag, alpha, rimStrength, 0f)
            };

            MyMapping mmap = MyMapping.MapDiscard(rc, meshCb);
            mmap.WriteAndPosition(ref mp);
            mmap.Unmap();

        }

        private void BindStandardMeshPipeline(MyRenderContext rc, DeviceContext ctx)
        {
            if (_boundVsMode == 1)
                return;
            ctx.InputAssembler.InputLayout = _meshStdLayout;
            rc.VertexShader.Set(_meshStdVs);
            _boundVsMode = 1;
        }

        private void BindCubeInstancedPipeline(MyRenderContext rc, DeviceContext ctx)
        {
            if (_boundVsMode == 2)
                return;
            ctx.InputAssembler.InputLayout = _meshCubeInstLayout;
            rc.VertexShader.Set(_meshCubeInstVs);
            _boundVsMode = 2;
        }

        private void BindGenericInstancedPipeline(MyRenderContext rc, DeviceContext ctx)
        {
            if (_boundVsMode == 3)
                return;
            ctx.InputAssembler.InputLayout = _meshGenInstLayout;
            rc.VertexShader.Set(_meshGenInstVs);
            _boundVsMode = 3;
        }

        private int DrawRenderableDirectLod0(
            MyRenderContext rc,
            DeviceContext ctx,
            IConstantBuffer meshCb,
            MyActor actor,
            MyRenderableComponent rendComp,
            Vector3D camPos,
            Matrix vpAt0,
            Vector4 gridColor,
            float xrayFlag,
            float alpha,
            float rimStrength)
        {
            MeshId model = rendComp.GetModel();
            LodMeshId lodMesh;
            if (model == MeshId.NULL || !MyMeshes.TryGetLodMesh(model, 0, out lodMesh) || lodMesh == LodMeshId.NULL)
                return 0;

            MyMeshBuffers bufs = lodMesh.Buffers;
            IIndexBuffer ib = bufs.IB;
            IVertexBuffer vb0 = bufs.VB0;
            IVertexBuffer vb1 = bufs.VB1;
            if (ib == null || vb0 == null || vb1 == null || ib.ElementCount <= 0 || vb0.ElementCount <= 0 || vb1.ElementCount <= 0)
                return 0;

            int stride0 = vb0.ByteSize / vb0.ElementCount;
            int stride1 = vb1.ByteSize / vb1.ElementCount;
            if (stride0 < 8 || stride1 < 4)
                return 0;

            Matrix worldAt0 = BuildWorldAt0(actor.WorldMatrix, camPos);
            WriteMeshConstants(rc, meshCb, worldAt0, vpAt0, gridColor, xrayFlag, alpha, rimStrength);

            BindStandardMeshPipeline(rc, ctx);
            ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(vb0.Buffer, stride0, 0));
            ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(vb1.Buffer, stride1, 0));
            ctx.InputAssembler.SetIndexBuffer(ib.Buffer, ib.Format == MyIndexBufferFormat.UShort ? Format.R16_UInt : Format.R32_UInt, 0);

            int partsNum = lodMesh.Info.PartsNum;
            if (partsNum > 0)
            {
                int draws = 0;
                for (int p = 0; p < partsNum; p++)
                {
                    MyMeshPartInfo1 partInfo = MyMeshes.GetMeshPart(model, 0, p).Info;
                    if (partInfo.IndexCount <= 0)
                        continue;

                    int matIdx = partInfo.Material.Index;
                    if (matIdx >= 0 && MyMeshMaterials1.Table != null && matIdx < MyMeshMaterials1.Table.Length)
                    {
                        if (IsGlassOrTransparentTechnique(MyMeshMaterials1.Table[matIdx].Technique))
                            continue;
                    }

                    ctx.DrawIndexed(partInfo.IndexCount, partInfo.StartIndex, partInfo.BaseVertex);
                    draws++;
                }
                return draws;
            }

            ctx.DrawIndexed(ib.ElementCount, 0, 0);
            return 1;
        }

        private static bool IsGlassOrTransparentTechnique(MyMeshDrawTechnique tech)
        {
            return tech == MyMeshDrawTechnique.GLASS
                || tech == MyMeshDrawTechnique.HOLO
                || tech == MyMeshDrawTechnique.SHIELD
                || tech == MyMeshDrawTechnique.SHIELD_LIT
                || tech == MyMeshDrawTechnique.DECAL
                || tech == MyMeshDrawTechnique.DECAL_NOPREMULT
                || tech == MyMeshDrawTechnique.DECAL_CUTOUT;
        }

        private void RenderFallbackObbBoxes(
            MyRenderContext rc,
            IRtvBindable target,
            IDepthStencil resolvedDepth,
            List<GridRenderSnapshot> grids,
            Vector3D camPos,
            Matrix vpAt0,
            float xrayFlag,
            bool xrayMode)
        {
            rc.SetRtv(target);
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

            for (int i = 0; i < grids.Count; i++)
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
                    Params = new Vector4(xrayFlag, xrayMode ? 0.28f : 0.36f, 0.75f, 0f)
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

        private void RenderDamageHeatmap(
            MyRenderContext rc,
            IRtvBindable target,
            IDepthStencil resolvedDepth,
            HeatmapBoxSnapshot[] boxes,
            Vector3D camPos,
            Matrix vpAt0,
            bool xrayMode)
        {
            try
            {
                int count = boxes.Length;
                if (count <= 0)
                    return;

                if (!EnsureHeatmapInstanceBuffer(count))
                    return;

                if (_heatmapCpuScratch.Length < count)
                    _heatmapCpuScratch = new HeatmapInstance[Math.Max(count, _heatmapCpuScratch.Length * 2)];

                uint cachedRoId = uint.MaxValue;
                bool cachedAlive = false;
                MatrixD cachedGridWorld = MatrixD.Identity;
                int written = 0;

                for (int i = 0; i < boxes.Length; i++)
                {
                    HeatmapBoxSnapshot b = boxes[i];

                    // Grid entity missing/closed: skip its boxes instead of drawing at a stale matrix.
                    if (b.GridRenderObjectId == uint.MaxValue)
                        continue;

                    if (b.GridRenderObjectId != cachedRoId)
                    {
                        cachedRoId = b.GridRenderObjectId;
                        MyActor actor = MyIDTracker<MyActor>.FindByID(cachedRoId);
                        cachedAlive = actor != null && !actor.IsDestroyed;
                        if (cachedAlive)
                            cachedGridWorld = actor.WorldMatrix;
                    }

                    if (!cachedAlive)
                        continue;

                    MatrixD gridWorld = cachedGridWorld;

                    Vector3D worldCenter = Vector3D.Transform((Vector3D)b.LocalCenter, gridWorld);
                    Vector3 relPos = (Vector3)(worldCenter - camPos);
                    Matrix scale = Matrix.CreateScale(b.HalfExtents * 2.0f);
                    Matrix rot = (Matrix)gridWorld.GetOrientation();
                    Matrix w = scale * rot;
                    w.Translation = relPos;

                    // Store transposed 3x4 affine rows so HLSL dot(float4(localPos, 1), RowN) transforms in 3 dots
                    _heatmapCpuScratch[written++] = new HeatmapInstance
                    {
                        Row0 = new Vector4(w.M11, w.M21, w.M31, w.M41),
                        Row1 = new Vector4(w.M12, w.M22, w.M32, w.M42),
                        Row2 = new Vector4(w.M13, w.M23, w.M33, w.M43),
                        Color = b.Color
                    };
                }

                count = written;
                if (count <= 0)
                    return;

                DeviceContext ctx = rc.DeviceContext;
                DataBox db = ctx.MapSubresource(_heatmapInstVb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                try
                {
                    Utilities.Write(db.DataPointer, _heatmapCpuScratch, 0, count);
                }
                finally
                {
                    ctx.UnmapSubresource(_heatmapInstVb, 0);
                }

                var hp = new HeatmapParams
                {
                    ViewProjAt0 = vpAt0,
                    Params = new Vector4(
                        xrayMode ? 1.0f : 0.0f,
                        xrayMode ? 0.68f : 0.62f,  // surface / xray alpha
                        0.32f,                      // internal penetration glow alpha (visible through wreck hull)
                        0.85f)                      // crisp block edge highlight
                };

                IConstantBuffer heatCb = rc.GetObjectCB(Marshal.SizeOf(typeof(HeatmapParams)));
                MyMapping hmap = MyMapping.MapDiscard(rc, heatCb);
                hmap.WriteAndPosition(ref hp);
                hmap.Unmap();

                rc.SetRtv(target);
                rc.SetBlendState(MyBlendStateManager.BlendTransparent);
                rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
                rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
                rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
                ctx.InputAssembler.InputLayout = _heatmapLayout;
                ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_cubeVb, Marshal.SizeOf(typeof(CubeVertex)), 0));
                ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(_heatmapInstVb, Marshal.SizeOf(typeof(HeatmapInstance)), 0));
                rc.VertexShader.Set(_heatmapVs);
                rc.PixelShader.Set(_heatmapPs);
                rc.VertexShader.SetConstantBuffer(1, heatCb);
                rc.PixelShader.SetConstantBuffer(1, heatCb);
                ctx.PixelShader.SetShaderResource(0, resolvedDepth.SrvDepth.Srv);

                ctx.DrawInstanced(36, count, 0, 0);

                ctx.PixelShader.SetShaderResource(0, null);
                ctx.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(null, 0, 0));
            }
            catch (Exception ex)
            {
                _heatmapFailed = true;
                Log.Error(ex, "SensorShaderPass.RenderDamageHeatmap failed; disabling heatmap overlay for this session");
            }
        }

        private bool EnsureHeatmapInstanceBuffer(int requiredCount)
        {
            if (_heatmapInstVb != null && _heatmapInstCapacity >= requiredCount)
                return true;

            SharpDX.Direct3D11.Device1 device = MyRender11.DeviceInstance;
            if (device == null)
                return false;

            if (_heatmapInstVb != null)
            {
                _heatmapInstVb.Dispose();
                _heatmapInstVb = null;
            }

            int cap = Math.Max(256, requiredCount);
            if (_heatmapInstCapacity > 0)
                cap = Math.Max(cap, _heatmapInstCapacity * 2);

            var desc = new BufferDescription
            {
                SizeInBytes = cap * Marshal.SizeOf(typeof(HeatmapInstance)),
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.VertexBuffer,
                CpuAccessFlags = CpuAccessFlags.Write,
                OptionFlags = ResourceOptionFlags.None,
                StructureByteStride = 0
            };

            _heatmapInstVb = new Buffer(device, desc);
            _heatmapInstCapacity = cap;
            return true;
        }

        private bool EnsureMeshDepthTarget(int width, int height)
        {
            if (_meshDepthDsv != null && _meshDepthWidth == width && _meshDepthHeight == height)
                return true;

            SharpDX.Direct3D11.Device1 device = MyRender11.DeviceInstance;
            if (device == null)
                return false;

            DisposeMeshDepthTarget();

            var texDesc = new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.D32_Float,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil,
                CpuAccessFlags = CpuAccessFlags.None,
                OptionFlags = ResourceOptionFlags.None
            };

            _meshDepthTex = new Texture2D(device, texDesc);
            _meshDepthDsv = new DepthStencilView(device, _meshDepthTex);
            _meshDepthWidth = width;
            _meshDepthHeight = height;
            return true;
        }

        private void DisposeMeshDepthTarget()
        {
            if (_meshDepthDsv != null) { _meshDepthDsv.Dispose(); _meshDepthDsv = null; }
            if (_meshDepthTex != null) { _meshDepthTex.Dispose(); _meshDepthTex = null; }
            _meshDepthWidth = 0;
            _meshDepthHeight = 0;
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

                InitializeMeshShaders(device);
                InitializeHeatmapShaders(device);

                _initialized = true;
                Log.Info("DX11 Sensor View shader pass initialized (mesh silhouettes=" + (!_meshFailed) + ", heatmap=" + (!_heatmapFailed) + ").");
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Error(ex, "SensorShaderPass.Initialize failed");
                Dispose();
                return false;
            }
        }

        private void InitializeMeshShaders(SharpDX.Direct3D11.Device1 device)
        {
            try
            {
                string meshSrc = LoadShaderSource("SensorMesh.hlsl", FallbackMeshHlsl);

                using (CompilationResult stdVs = ShaderBytecode.Compile(meshSrc, "VSMainStandard", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult cubeVs = ShaderBytecode.Compile(meshSrc, "VSMainCubeInstanced", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult genVs = ShaderBytecode.Compile(meshSrc, "VSMainGenericInstanced", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult ps = ShaderBytecode.Compile(meshSrc, "PSMain", "ps_5_0", ShaderFlags.OptimizationLevel3))
                {
                    _meshStdVs = new VertexShader(device, stdVs.Bytecode);
                    _meshCubeInstVs = new VertexShader(device, cubeVs.Bytecode);
                    _meshGenInstVs = new VertexShader(device, genVs.Bytecode);
                    _meshPs = new PixelShader(device, ps.Bytecode);

                    _meshStdLayout = new InputLayout(device, stdVs.Bytecode, new[]
                    {
                        new InputElement("POSITION", 0, Format.R16G16B16A16_Float, 0, 0, InputClassification.PerVertexData, 0),
                        new InputElement("NORMAL", 0, Format.R16G16_UInt, 0, 1, InputClassification.PerVertexData, 0)
                    });

                    _meshCubeInstLayout = new InputLayout(device, cubeVs.Bytecode, new[]
                    {
                        new InputElement("POSITION", 0, Format.R16G16B16A16_Float, 0, 0, InputClassification.PerVertexData, 0),
                        new InputElement("NORMAL", 0, Format.R16G16_UInt, 0, 1, InputClassification.PerVertexData, 0),
                        new InputElement("TEXCOORD", 0, Format.R32G32B32A32_Float, 32, 2, InputClassification.PerInstanceData, 1)
                    });

                    _meshGenInstLayout = new InputLayout(device, genVs.Bytecode, new[]
                    {
                        new InputElement("POSITION", 0, Format.R16G16B16A16_Float, 0, 0, InputClassification.PerVertexData, 0),
                        new InputElement("NORMAL", 0, Format.R16G16_UInt, 0, 1, InputClassification.PerVertexData, 0),
                        new InputElement("TEXCOORD", 0, Format.R16G16B16A16_Float, 0, 2, InputClassification.PerInstanceData, 1),
                        new InputElement("TEXCOORD", 1, Format.R16G16B16A16_Float, 8, 2, InputClassification.PerInstanceData, 1),
                        new InputElement("TEXCOORD", 2, Format.R16G16B16A16_Float, 16, 2, InputClassification.PerInstanceData, 1)
                    });
                }

                var dsDesc = new DepthStencilStateDescription
                {
                    IsDepthEnabled = true,
                    DepthWriteMask = DepthWriteMask.All,
                    DepthComparison = Comparison.GreaterEqual,
                    IsStencilEnabled = false
                };
                _meshDepthState = new DepthStencilState(device, dsDesc);
            }
            catch (Exception ex)
            {
                _meshFailed = true;
                Log.Error(ex, "SensorShaderPass.InitializeMeshShaders failed; using OBB fallback");
                DisposeMeshResources();
            }
        }

        private void InitializeHeatmapShaders(SharpDX.Direct3D11.Device1 device)
        {
            try
            {
                string heatSrc = LoadShaderSource("SensorHeatmap.hlsl", FallbackHeatmapHlsl);

                using (CompilationResult vs = ShaderBytecode.Compile(heatSrc, "VSMain", "vs_5_0", ShaderFlags.OptimizationLevel3))
                using (CompilationResult ps = ShaderBytecode.Compile(heatSrc, "PSMain", "ps_5_0", ShaderFlags.OptimizationLevel3))
                {
                    _heatmapVs = new VertexShader(device, vs.Bytecode);
                    _heatmapPs = new PixelShader(device, ps.Bytecode);

                    _heatmapLayout = new InputLayout(device, vs.Bytecode, new[]
                    {
                        new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0, InputClassification.PerVertexData, 0),
                        new InputElement("NORMAL", 0, Format.R32G32B32_Float, 12, 0, InputClassification.PerVertexData, 0),
                        new InputElement("TEXCOORD", 0, Format.R32G32B32A32_Float, 0, 1, InputClassification.PerInstanceData, 1),
                        new InputElement("TEXCOORD", 1, Format.R32G32B32A32_Float, 16, 1, InputClassification.PerInstanceData, 1),
                        new InputElement("TEXCOORD", 2, Format.R32G32B32A32_Float, 32, 1, InputClassification.PerInstanceData, 1),
                        new InputElement("TEXCOORD", 3, Format.R32G32B32A32_Float, 48, 1, InputClassification.PerInstanceData, 1)
                    });
                }
            }
            catch (Exception ex)
            {
                _heatmapFailed = true;
                Log.Error(ex, "SensorShaderPass.InitializeHeatmapShaders failed");
                DisposeHeatmapResources();
            }
        }

        private void DisposeHeatmapResources()
        {
            if (_heatmapInstVb != null) { _heatmapInstVb.Dispose(); _heatmapInstVb = null; }
            _heatmapInstCapacity = 0;
            if (_heatmapLayout != null) { _heatmapLayout.Dispose(); _heatmapLayout = null; }
            if (_heatmapPs != null) { _heatmapPs.Dispose(); _heatmapPs = null; }
            if (_heatmapVs != null) { _heatmapVs.Dispose(); _heatmapVs = null; }
        }

        private string LoadShaderSource(string fileName, string fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(_assetFolder))
                {
                    string path = Path.Combine(_assetFolder, fileName);
                    if (File.Exists(path))
                        return File.ReadAllText(path);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SensorShaderPass.LoadShaderSource(" + fileName + ")");
            }
            return fallback;
        }

        private static CubeVertex[] BuildUnitCube()
        {
            var list = new CubeVertex[36];
            int idx = 0;

            Action<Vector3, Vector3, Vector3, Vector3, Vector3> addFace = (a, b, c, d, n) =>
            {
                list[idx++] = new CubeVertex { Position = a, Normal = n };
                list[idx++] = new CubeVertex { Position = b, Normal = n };
                list[idx++] = new CubeVertex { Position = c, Normal = n };
                list[idx++] = new CubeVertex { Position = a, Normal = n };
                list[idx++] = new CubeVertex { Position = c, Normal = n };
                list[idx++] = new CubeVertex { Position = d, Normal = n };
            };

            const float h = 0.5f;
            addFace(new Vector3(-h, -h,  h), new Vector3( h, -h,  h), new Vector3( h,  h,  h), new Vector3(-h,  h,  h), Vector3.Backward);
            addFace(new Vector3( h, -h, -h), new Vector3(-h, -h, -h), new Vector3(-h,  h, -h), new Vector3( h,  h, -h), Vector3.Forward);
            addFace(new Vector3( h, -h,  h), new Vector3( h, -h, -h), new Vector3( h,  h, -h), new Vector3( h,  h,  h), Vector3.Right);
            addFace(new Vector3(-h, -h, -h), new Vector3(-h, -h,  h), new Vector3(-h,  h,  h), new Vector3(-h,  h, -h), Vector3.Left);
            addFace(new Vector3(-h,  h,  h), new Vector3( h,  h,  h), new Vector3( h,  h, -h), new Vector3(-h,  h, -h), Vector3.Up);
            addFace(new Vector3(-h, -h, -h), new Vector3( h, -h, -h), new Vector3( h, -h,  h), new Vector3(-h, -h,  h), Vector3.Down);

            return list;
        }

        private void DisposeMeshResources()
        {
            DisposeMeshDepthTarget();
            if (_meshDepthState != null) { _meshDepthState.Dispose(); _meshDepthState = null; }
            if (_meshGenInstLayout != null) { _meshGenInstLayout.Dispose(); _meshGenInstLayout = null; }
            if (_meshCubeInstLayout != null) { _meshCubeInstLayout.Dispose(); _meshCubeInstLayout = null; }
            if (_meshStdLayout != null) { _meshStdLayout.Dispose(); _meshStdLayout = null; }
            if (_meshPs != null) { _meshPs.Dispose(); _meshPs = null; }
            if (_meshGenInstVs != null) { _meshGenInstVs.Dispose(); _meshGenInstVs = null; }
            if (_meshCubeInstVs != null) { _meshCubeInstVs.Dispose(); _meshCubeInstVs = null; }
            if (_meshStdVs != null) { _meshStdVs.Dispose(); _meshStdVs = null; }
        }

        public void Dispose()
        {
            DisposeHeatmapResources();
            DisposeMeshResources();
            if (_cubeVb != null) { _cubeVb.Dispose(); _cubeVb = null; }
            if (_cubeLayout != null) { _cubeLayout.Dispose(); _cubeLayout = null; }
            if (_gridPs != null) { _gridPs.Dispose(); _gridPs = null; }
            if (_gridVs != null) { _gridVs.Dispose(); _gridVs = null; }
            if (_worldPs != null) { _worldPs.Dispose(); _worldPs = null; }
            if (_worldVs != null) { _worldVs.Dispose(); _worldVs = null; }
            _initialized = false;
        }

        private const string FallbackWorldHlsl = @"
Texture2D<float4> SceneTex : register(t0);
Texture2D<float>  DepthTex : register(t1);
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

        private const string FallbackMeshHlsl = @"
Texture2D<float> DepthTex : register(t0);
cbuffer MeshParams : register(b1) { row_major float4x4 WorldAt0; row_major float4x4 ViewProjAt0; float4 GridColor; float4 Params; };
struct VSInStandard { float4 PackedPos : POSITION; uint2 PackedNormal : NORMAL; };
struct VSInCubeInstanced { float4 PackedPos : POSITION; uint2 PackedNormal : NORMAL; float4 CubeTransform : TEXCOORD0; };
struct VSInGenericInstanced { float4 PackedPos : POSITION; uint2 PackedNormal : NORMAL; float4 Row0 : TEXCOORD0; float4 Row1 : TEXCOORD1; float4 Row2 : TEXCOORD2; };
struct VSOut { float4 Pos : SV_Position; float3 WorldNormal : TEXCOORD0; float3 ViewRelPos : TEXCOORD1; };
static const float3 PACKED_DIR[6] = { float3(0,0,-1), float3(0,0,1), float3(-1,0,0), float3(1,0,0), float3(0,1,0), float3(0,-1,0) };
float4 UnpackPos(float4 p) { return float4(p.xyz * p.w, 1.0); }
float3 UnpackNrm(uint2 p) { float zs = -1.0; if (p.x > 32767u) { zs = 1.0; p.x &= 32767u; } float3 n = float3(((float)p.x)/32767.0, ((float)p.y)/32767.0, 0.0); n.xy = 2.0*n.xy - 1.0; n.z = zs * sqrt(saturate(1.0 - dot(n.xy, n.xy))); return n; }
VSOut ToOut(float4 lp, float3 ln) { VSOut o; float4 wr = mul(lp, WorldAt0); o.Pos = mul(wr, ViewProjAt0); o.ViewRelPos = wr.xyz; o.WorldNormal = mul(ln, (float3x3)WorldAt0); return o; }
VSOut VSMainStandard(VSInStandard v) { return ToOut(UnpackPos(v.PackedPos), UnpackNrm(v.PackedNormal)); }
VSOut VSMainCubeInstanced(VSInCubeInstanced v) { float4 lp = UnpackPos(v.PackedPos); float3 ln = UnpackNrm(v.PackedNormal); uint idx = (uint)round(v.CubeTransform.w); uint fi = min(idx/6u, 5u); uint ui = min(idx - fi*6u, 5u); float3 fwd = PACKED_DIR[fi]; float3 up = PACKED_DIR[ui]; float3 rt = cross(up, -fwd); return ToOut(float4(lp.x*rt + lp.y*up + lp.z*(-fwd) + v.CubeTransform.xyz, 1.0), ln.x*rt + ln.y*up + ln.z*(-fwd)); }
VSOut VSMainGenericInstanced(VSInGenericInstanced v) { float4 lp = UnpackPos(v.PackedPos); float3 ln = UnpackNrm(v.PackedNormal); return ToOut(float4(dot(lp, v.Row0), dot(lp, v.Row1), dot(lp, v.Row2), 1.0), float3(dot(ln, v.Row0.xyz), dot(ln, v.Row1.xyz), dot(ln, v.Row2.xyz))); }
float4 PSMain(VSOut i) : SV_Target {
    if (Params.x < 0.5) { float sd = DepthTex.Load(int3(i.Pos.xy, 0)); if (i.Pos.z < sd - 0.00035) discard; }
    float3 N = normalize(i.WorldNormal); float3 V = normalize(-i.ViewRelPos); float nv = saturate(abs(dot(N, V)));
    float nl = dot(N, normalize(float3(0.35, 0.82, 0.45))) * 0.5 + 0.5;
    float diff = lerp(0.38, 1.02, nl * 0.65 + lerp(0.55, 1.0, nv) * 0.35);
    float rim = pow(1.0 - nv, 2.2) * Params.z;
    return float4(GridColor.rgb * (diff + rim * 0.85) + float3(0.12, 0.12, 0.14) * rim, saturate(Params.y + rim * 0.15));
}";

        private const string FallbackHeatmapHlsl = @"
Texture2D<float> DepthTex : register(t0);
cbuffer HeatmapParams : register(b1) { row_major float4x4 ViewProjAt0; float4 Params; };
struct VSIn { float3 Pos : POSITION; float3 Normal : NORMAL; float4 Row0 : TEXCOORD0; float4 Row1 : TEXCOORD1; float4 Row2 : TEXCOORD2; float4 Color : TEXCOORD3; };
struct VSOut { float4 Pos : SV_Position; float3 LocalPos : TEXCOORD0; float3 WorldNormal : TEXCOORD1; float4 Color : TEXCOORD2; };
VSOut VSMain(VSIn v) {
    VSOut o; float4 lp = float4(v.Pos, 1.0);
    float3 wr = float3(dot(lp, v.Row0), dot(lp, v.Row1), dot(lp, v.Row2));
    o.Pos = mul(float4(wr, 1.0), ViewProjAt0); o.LocalPos = v.Pos;
    o.WorldNormal = normalize(float3(dot(v.Normal, v.Row0.xyz), dot(v.Normal, v.Row1.xyz), dot(v.Normal, v.Row2.xyz)));
    o.Color = v.Color; return o;
}
float4 PSMain(VSOut i) : SV_Target {
    float3 a = abs(i.LocalPos);
    float edge = saturate(step(0.44, max(a.y, a.z))*step(0.44, a.x) + step(0.44, max(a.x, a.z))*step(0.44, a.y) + step(0.44, max(a.x, a.y))*step(0.44, a.z));
    float shade = lerp(0.72, 1.12, dot(normalize(i.WorldNormal), normalize(float3(0.35, 0.85, 0.40))) * 0.5 + 0.5);
    float alphaScale = Params.y; float glowBoost = 1.0;
    if (Params.x < 0.5) { float sd = DepthTex.Load(int3(i.Pos.xy, 0)); if (i.Pos.z < sd - 0.00035) { alphaScale = Params.z; glowBoost = 0.85; } }
    return float4(i.Color.rgb * (shade + edge * Params.w) * glowBoost, saturate(i.Color.a * alphaScale + edge * (alphaScale * 0.45)));
}";
    }
}
