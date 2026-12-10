using System.Collections.Generic;
using Impostors.Data;
using UnityEngine;
using UnityEngine.Rendering;

namespace Impostors
{
    /// <summary>The camera and main light that one frame's instance state describes. Filled by the renderer feature.</summary>
    internal struct InstanceStateView
    {
        public Vector3 CameraPosition;
        public bool Orthographic;
        public Vector3 CameraBack;
        public Vector3 MainLightDirection;
        public bool HasMainLight;
        public float ProjectionScale;
    }

    /// <remarks>
    /// Per-instance view state. The impostor vertex shader used to rebuild an instance's view frames, weights, detail,
    /// hue and self-shadow frames at every proxy vertex and pass them on in ten attribute slots, which made small
    /// impostors bound by vertex work. A compute pass now writes them once per visible instance, per camera and for the
    /// main light, and the passes read them by DOTS instance index.
    ///
    /// Two global buffers hold one record per instance slot of every prototype of every live renderer: one for the
    /// camera, one for the main light's shadow caster. Each prototype's materials carry the offset of its slots.
    /// The compute walks exactly the impostor ranges of the views' GPU visible lists, collected when culling finishes.
    /// </remarks>
    public sealed unsafe partial class ImpostorWorldRenderer
    {
        private const int STATE_WORDS = 2;
        private const int STATE_THREADS = 64;
        private const int MAXIMUM_STATE_GROUPS = 65535;
        private const float STATE_GROWTH = 1.25f;
        private const string STATE_SHADER = "ImpostorInstanceState";

        private static readonly int CameraStateId = Shader.PropertyToID("_ImpostorInstanceState");
        private static readonly int LightStateId = Shader.PropertyToID("_ImpostorLightState");
        private static readonly int StateOffsetId = Shader.PropertyToID("_ImpostorStateOffset");
        private static readonly int InstancesId = Shader.PropertyToID("_Instances");
        private static readonly int VisibleId = Shader.PropertyToID("_Visible");
        private static readonly int StateId = Shader.PropertyToID("_State");
        private static readonly int CapacityId = Shader.PropertyToID("_Capacity");
        private static readonly int CountId = Shader.PropertyToID("_Count");
        private static readonly int FirstId = Shader.PropertyToID("_First");
        private static readonly int VisibleOffsetId = Shader.PropertyToID("_VisibleOffset");
        private static readonly int KernelStateOffsetId = Shader.PropertyToID("_StateOffset");
        private static readonly int ReservedBytesId = Shader.PropertyToID("_ReservedBytes");
        private static readonly int CameraPositionId = Shader.PropertyToID("_CameraPositionWS");
        private static readonly int CameraBackId = Shader.PropertyToID("_CameraBackWS");
        private static readonly int MainLightDirectionId = Shader.PropertyToID("_MainLightDirectionWS");
        private static readonly int ProjectionScaleId = Shader.PropertyToID("_ProjectionScale");
        private static readonly int GlobalProjectionScaleId = Shader.PropertyToID("_ImpostorProjectionScale");
        private static readonly int FrameTableId = Shader.PropertyToID("_ImpostorFrameTable");
        private static readonly int KernelFrameTableId = Shader.PropertyToID("_FrameTable");
        private static readonly int FrameTableOffsetId = Shader.PropertyToID("_ImpostorFrameTableOffset");
        private static readonly int KernelFrameTableOffsetId = Shader.PropertyToID("_FrameTableOffset");
        private const int FRAME_ROWS = 3;

        private static GraphicsBuffer _cameraState;
        private static GraphicsBuffer _lightState;
        private static GraphicsBuffer _frameTable;
        private static ComputeShader _stateShader;
        private static StateKernels _kernels;

        // Impostor and fade materials of each prototype, which carry its state offset.
        private readonly List<Material[]> _stateMaterials = new();

        // Prototype of each entry of _proxyLods.
        private readonly List<int> _proxyPrototypes = new();

        // Impostor draw ranges of the views culled by the latest culling call, and whether a view drew without a visible
        // list buffer, so every slot needs state.
        private readonly List<StateRange> _cameraRanges = new();
        private readonly List<StateRange> _lightRanges = new();
        private bool _cameraNeedsAllSlots;
        private bool _lightNeedsAllSlots;
        private int _rangesPass = -1;

        private struct StateRange
        {
            public int Prototype;
            public int VisibleOffset;
            public int Count;
            public GraphicsBuffer Visible;
        }

        private struct StateKernels
        {
            public int CameraVisible;
            public int CameraAll;
            public int LightVisible;
            public int LightAll;
            public int FrameTable;
        }

        /// <summary>For tests and comparisons: draws every view with the per-vertex path.</summary>
        internal static bool ForcePerVertexState { get; set; }

        /// <summary>Whether this device can compute instance state. The shaders keep the per-vertex path otherwise.</summary>
        internal static bool SupportsInstanceState => !ForcePerVertexState && SystemInfo.supportsComputeShaders && StateShader;

        private static ComputeShader StateShader
        {
            get
            {
                if (!_stateShader)
                {
                    _stateShader = Resources.Load<ComputeShader>(STATE_SHADER);
                    if (_stateShader)
                    {
                        _kernels = new StateKernels
                        {
                            CameraVisible = _stateShader.FindKernel("CameraVisible"),
                            CameraAll = _stateShader.FindKernel("CameraAll"),
                            LightVisible = _stateShader.FindKernel("LightVisible"),
                            LightAll = _stateShader.FindKernel("LightAll"),
                            FrameTable = _stateShader.FindKernel("FrameTable"),
                        };
                    }
                }

                return _stateShader;
            }
        }

        private void TrackStateMaterials(int prototype, Material material, Material fadeMaterial)
        {
            while (_stateMaterials.Count <= prototype)
            {
                _stateMaterials.Add(null);
            }

            _stateMaterials[prototype] = fadeMaterial ? new[] { material, fadeMaterial } : new[] { material };
        }

        private void ClearInstanceState()
        {
            _stateMaterials.Clear();
            _proxyPrototypes.Clear();
            _proxyLevelCounts.Clear();
            _cameraRanges.Clear();
            _lightRanges.Clear();
            _rangesPass = -1;
        }

        /// <summary>Starts collecting ranges anew for the first view of each culling call.</summary>
        private void BeginStateRanges(BatchCullingViewType viewType)
        {
            if (_rangesPass != _finishedPasses)
            {
                _rangesPass = _finishedPasses;
                _cameraRanges.Clear();
                _lightRanges.Clear();
                _cameraNeedsAllSlots = false;
                _lightNeedsAllSlots = false;
            }

            // Views that cannot draw indirectly still draw impostors, from CPU-side visible lists.
            if (!IndirectDraws)
            {
                _cameraNeedsAllSlots |= viewType == BatchCullingViewType.Camera;
                _lightNeedsAllSlots |= viewType == BatchCullingViewType.Light;
            }
        }

        /// <summary>Records the impostor draw ranges of a culled view. Runs once its jobs completed, before it draws.</summary>
        private void CollectStateRanges(ViewState view, GraphicsBuffer visible)
        {
            if (visible == null)
            {
                if (view.Camera)
                {
                    _cameraNeedsAllSlots = true;
                }
                else
                {
                    _lightNeedsAllSlots = true;
                }

                return;
            }

            List<StateRange> ranges = view.Camera ? _cameraRanges : _lightRanges;
            CullingViewScratch scratch = view.Scratch;
            for (int i = 0; i < scratch.Keys.Length; i++)
            {
                DrawBinOutput bin = scratch.Bins[i];
                int prototype = bin.Count > 0 ? ProxyPrototype(scratch.Keys[i].Lod) : -1;
                if (prototype >= 0)
                {
                    ranges.Add(new StateRange
                    {
                        Prototype = prototype,
                        VisibleOffset = bin.VisibleOffset,
                        Count = bin.Count,
                        Visible = visible,
                    });
                }
            }
        }

        private int ProxyPrototype(int lod)
        {
            for (int i = 0; i < _proxyLods.Count; i++)
            {
                if (lod >= _proxyLods[i] && lod < _proxyLods[i] + _proxyLevelCounts[i])
                {
                    return _proxyPrototypes[i];
                }
            }

            return -1;
        }

        private bool HasInstanceState => !_disposed && _stateMaterials.Count > 0 && _stateMaterials.Count <= _capacities.Count
            && _stateMaterials.Count <= _buffers.Count;

        /// <summary>
        /// Writes the camera's and main light's state for every impostor the latest culling call made visible, and binds
        /// both buffers. Returns false when the device cannot, so the caller keeps the per-vertex path.
        /// </summary>
        internal static bool DispatchInstanceState(CommandBuffer cmd, in InstanceStateView view)
        {
            // Strip proxies pick their rows by projected size; every camera pass must agree, so they read this value.
            cmd.SetGlobalFloat(GlobalProjectionScaleId, view.ProjectionScale);
            ComputeShader shader = StateShader;
            if (!shader || !SystemInfo.supportsComputeShaders)
            {
                return false;
            }

            int total = 0;
            int frames = 0;
            foreach (ImpostorWorldRenderer renderer in LiveRenderers)
            {
                if (renderer.HasInstanceState)
                {
                    // URP records this pass before Unity reports that culling finished. Finishing the views here completes
                    // their jobs and uploads their visible lists, which collects the ranges; the callback then has no work.
                    renderer.FinishIndirectViews();
                    for (int p = 0; p < renderer._stateMaterials.Count; p++)
                    {
                        total += renderer._capacities[p];
                        frames += FrameCount(renderer._stateMaterials[p]);
                    }
                }
            }

            EnsureStateBuffer(ref _cameraState, "Impostor camera state", total);
            EnsureStateBuffer(ref _lightState, "Impostor light state", total);
            EnsureFrameTable(frames);
            cmd.SetComputeBufferParam(shader, _kernels.FrameTable, KernelFrameTableId, _frameTable);

            cmd.SetComputeIntParam(shader, ReservedBytesId, RESERVED_INSTANCE_BYTES);
            cmd.SetComputeVectorParam(shader, CameraPositionId, new Vector4(view.CameraPosition.x, view.CameraPosition.y,
                view.CameraPosition.z, view.Orthographic ? 1 : 0));
            cmd.SetComputeVectorParam(shader, CameraBackId, view.CameraBack);
            cmd.SetComputeFloatParam(shader, ProjectionScaleId, view.ProjectionScale);
            cmd.SetComputeBufferParam(shader, _kernels.CameraVisible, StateId, _cameraState);
            cmd.SetComputeBufferParam(shader, _kernels.CameraAll, StateId, _cameraState);
            cmd.SetComputeBufferParam(shader, _kernels.LightVisible, StateId, _lightState);
            cmd.SetComputeBufferParam(shader, _kernels.LightAll, StateId, _lightState);

            int offset = 0;
            int frameOffset = 0;
            foreach (ImpostorWorldRenderer renderer in LiveRenderers)
            {
                if (renderer.HasInstanceState)
                {
                    renderer.DispatchRenderer(cmd, shader, view, ref offset, ref frameOffset);
                }

                // Each culling call's ranges serve exactly one camera, so a later camera never replays them.
                renderer._cameraRanges.Clear();
                renderer._lightRanges.Clear();
                renderer._cameraNeedsAllSlots = false;
                renderer._lightNeedsAllSlots = false;
            }

            cmd.SetGlobalBuffer(CameraStateId, _cameraState);
            cmd.SetGlobalBuffer(LightStateId, _lightState);
            cmd.SetGlobalBuffer(FrameTableId, _frameTable);
            return true;
        }

        private void DispatchRenderer(CommandBuffer cmd, ComputeShader shader, in InstanceStateView view, ref int offset,
            ref int frameOffset)
        {
            for (int p = 0; p < _stateMaterials.Count; p++)
            {
                int capacity = _capacities[p];
                Material[] materials = _stateMaterials[p];
                int frames = FrameCount(materials);
                if (materials == null || capacity == 0)
                {
                    offset += capacity;
                    frameOffset += frames;
                    continue;
                }

                Material source = materials[0];
                foreach (Material material in materials)
                {
                    SetIfChanged(material, StateOffsetId, offset);
                    SetIfChanged(material, FrameTableOffsetId, frameOffset);
                }

                bool selfShadow = view.HasMainLight && source.IsKeywordEnabled(ImpostorShaderKeywords.SELF_SHADOW_VOLUME);
                Vector3 light = view.MainLightDirection;
                cmd.SetComputeVectorParam(shader, MainLightDirectionId, new Vector4(light.x, light.y, light.z, selfShadow ? 1 : 0));
                cmd.SetComputeVectorParam(shader, ImpostorShaderProperties.CaptureCenter, source.GetVector(ImpostorShaderProperties.CaptureCenter));
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.CaptureRadius, source.GetFloat(ImpostorShaderProperties.CaptureRadius));
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.Frames, source.GetFloat(ImpostorShaderProperties.Frames));
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.DetailFullPixels, source.GetFloat(ImpostorShaderProperties.DetailFullPixels));
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.DetailReducedPixels, source.GetFloat(ImpostorShaderProperties.DetailReducedPixels));
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.SingleViewAtLowestDetail, source.GetFloat(ImpostorShaderProperties.SingleViewAtLowestDetail));
                // The frame rows are cheap (one thread per frame) and follow rebakes without any bookkeeping.
                Texture rectangles = source.GetTexture(ImpostorShaderProperties.FrameRectangles);
                cmd.SetComputeTextureParam(shader, _kernels.FrameTable, ImpostorShaderProperties.FrameRectangles,
                    rectangles ? rectangles : Texture2D.blackTexture);
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.HasFrameRectangles,
                    rectangles ? source.GetFloat(ImpostorShaderProperties.HasFrameRectangles) : 0);
                cmd.SetComputeFloatParam(shader, ImpostorShaderProperties.Border, source.GetFloat(ImpostorShaderProperties.Border));
                cmd.SetComputeIntParam(shader, KernelFrameTableOffsetId, frameOffset);
                Dispatch(cmd, shader, _kernels.FrameTable, frames);

                cmd.SetComputeIntParam(shader, CapacityId, capacity);
                cmd.SetComputeIntParam(shader, KernelStateOffsetId, offset);
                GraphicsBuffer instances = _buffers[p];
                DispatchView(cmd, shader, p, instances, capacity, _cameraNeedsAllSlots, _cameraRanges,
                    _kernels.CameraAll, _kernels.CameraVisible);
                if (view.HasMainLight)
                {
                    DispatchView(cmd, shader, p, instances, capacity, _lightNeedsAllSlots, _lightRanges,
                        _kernels.LightAll, _kernels.LightVisible);
                }

                offset += capacity;
                frameOffset += frames;
            }
        }

        private static int FrameCount(Material[] materials)
        {
            float frames = materials != null && materials.Length > 0 && materials[0] ? materials[0].GetFloat(ImpostorShaderProperties.Frames) : 0;
            return Mathf.Max(0, Mathf.RoundToInt(frames * frames));
        }

        private static void SetIfChanged(Material material, int id, float value)
        {
            if (material.GetFloat(id) != value)
            {
                material.SetFloat(id, value);
            }
        }

        private static void EnsureFrameTable(int frames)
        {
            int rows = Mathf.Max(1, frames) * FRAME_ROWS;
            if (_frameTable != null && _frameTable.count >= rows)
            {
                return;
            }

            _frameTable?.Release();
            _frameTable = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.CeilToInt(rows * STATE_GROWTH),
                sizeof(float) * 4) { name = "Impostor frame table" };
        }

        private static void DispatchView(CommandBuffer cmd, ComputeShader shader, int prototype, GraphicsBuffer instances,
            int capacity, bool allSlots, List<StateRange> ranges, int allKernel, int visibleKernel)
        {
            if (allSlots)
            {
                cmd.SetComputeBufferParam(shader, allKernel, InstancesId, instances);
                Dispatch(cmd, shader, allKernel, capacity);
                return;
            }

            cmd.SetComputeBufferParam(shader, visibleKernel, InstancesId, instances);
            foreach (StateRange range in ranges)
            {
                // A view's buffers can be replaced once Unity culls it again; never bind a released one.
                if (range.Prototype != prototype || range.Visible == null || !range.Visible.IsValid())
                {
                    continue;
                }

                cmd.SetComputeBufferParam(shader, visibleKernel, VisibleId, range.Visible);
                cmd.SetComputeIntParam(shader, VisibleOffsetId, range.VisibleOffset);
                Dispatch(cmd, shader, visibleKernel, range.Count);
            }
        }

        /// <summary>Covers <paramref name="count"/> threads in dispatches below the group-count limit.</summary>
        private static void Dispatch(CommandBuffer cmd, ComputeShader shader, int kernel, int count)
        {
            cmd.SetComputeIntParam(shader, CountId, count);
            const int CHUNK = MAXIMUM_STATE_GROUPS * STATE_THREADS;
            for (int first = 0; first < count; first += CHUNK)
            {
                cmd.SetComputeIntParam(shader, FirstId, first);
                int threads = Mathf.Min(CHUNK, count - first);
                cmd.DispatchCompute(shader, kernel, (threads + STATE_THREADS - 1) / STATE_THREADS, 1, 1);
            }
        }

        private static void EnsureStateBuffer(ref GraphicsBuffer buffer, string name, int slots)
        {
            int words = Mathf.Max(1, slots) * STATE_WORDS;
            if (buffer != null && buffer.count >= words)
            {
                return;
            }

            buffer?.Release();
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.CeilToInt(words * STATE_GROWTH),
                sizeof(uint) * 4) { name = name };
        }

        internal static void ReleaseInstanceState()
        {
            _cameraState?.Release();
            _cameraState = null;
            _lightState?.Release();
            _lightState = null;
            _frameTable?.Release();
            _frameTable = null;
        }
    }
}
