#ifndef IMPOSTOR_CORE
#define IMPOSTOR_CORE
#define _ALPHATEST_ON 1
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
// Forward+ defines _ADDITIONAL_LIGHTS even when the camera sees only the sun.
// Keep its main-light and reflection-probe paths, but omit the empty light loop.
#if defined(_IMPOSTOR_NO_ADDITIONAL_LIGHTS)
#undef _ADDITIONAL_LIGHTS
#undef _ADDITIONAL_LIGHTS_VERTEX
#endif
#include "ImpostorSunShadows.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/SpecularHighlights.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/EnvironmentReflections.hlsl"
#include "ImpostorMainLight.hlsl"
// Distance fog follows the reconstructed surface rather than the proxy quad. BlendDistanceFog reads the
// eye depth from SV_Position.w in perspective and the device depth from SV_Position.z in orthographic views.
float4 ImpostorFogPosition(float4 positionCS)
{
 float depth=positionCS.z/positionCS.w;
 // OpenGL clip depth spans -1 to 1, while SV_Position depth spans 0 to 1 on every API.
 if(UNITY_NEAR_CLIP_VALUE<0)depth=depth*.5+.5;
 return float4(0,0,depth,positionCS.w);
}
#if defined(LOD_FADE_CROSSFADE)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
CBUFFER_START(UnityPerMaterial)
float4 _CaptureCenter, _BoundsMin, _BoundsMax;
float4 _ProxyBoundsMin, _ProxyBoundsMax;
float _CaptureRadius,_Frames,_Border,_Cutoff;
float _HasEmission;
float _HasUniformReflectance;
float4 _UniformReflectance;
float _HasFrameRectangles;
float _SelfShadowStrength;
float4 _BaseColor;
float _BaseColorGain, _OcclusionStrength, _SmoothnessScale;
float _AlbedoContrast, _AlbedoSaturation, _AlbedoLift;
float4 _HueVariation, _SpecularTint, _EmissionTint;
float _SpecularStrength, _SmoothnessOffset, _OcclusionContrast, _OcclusionOffset, _EmissionStrength;
float _NormalStrength, _MetallicInfluence;
float _SelfShadowNormalBias, _SelfShadowPower;
// The material's ImpostorTier; x Medium and y Low transition screen heights, z the LOD size they are relative to.
float _ImpostorTier;
float4 _ImpostorTierHeights;
float4 _SelfShadowInterior, _SelfShadowPadding;
float4 _SubsurfaceScatteringTint;
float _SubsurfaceScatteringStrength, _SubsurfaceScatteringRoughness, _SubsurfaceScatteringAmbient;
float _ShadowReceiverBias;
float _ImpostorLiveShadows;
float _ImpostorStateOffset;
// Set with the state offset: the prototype's first frame in _ImpostorFrameTable.
float _ImpostorFrameTableOffset;
float4 _StripPixels, _StripDistances, _StripRowCounts;
float _StripElevation;
// Far thinning: x min and y max distance, y 0 when off, z share kept beyond y (ImpostorDefinition.FarThinningDistances).
float4 _FarThinning;
CBUFFER_END
bool ImpostorCastsLiveShadows() { return _ImpostorLiveShadows > .5; }
TEXTURE2D(_FrameRectangles);SAMPLER(sampler_FrameRectangles);
TEXTURE2D_HALF(_StripRows);
TEXTURE2D_ARRAY(_BaseArray);SAMPLER(sampler_BaseArray);
TEXTURE2D_ARRAY(_SurfaceArray);SAMPLER(sampler_SurfaceArray);
TEXTURE2D_ARRAY(_ReflectanceArray);SAMPLER(sampler_ReflectanceArray);
#if defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
TEXTURE2D_ARRAY(_MaterialDataArray);SAMPLER(sampler_MaterialDataArray);
#endif
TEXTURE2D_ARRAY(_EmissionArray);SAMPLER(sampler_EmissionArray);
TEXTURE2D_ARRAY(_DepthArray);SAMPLER(sampler_DepthArray);

float3 _LightDirection,_LightPosition;
float4x4 _BakeViewProjection;
float3 _BakeDirectionWS;
#include "ImpostorViewSelection.hlsl"
// Inverse transforms from the object-to-world matrix alone. Impostor instances only have positive uniform scale, so the
// inverse is the transpose divided by the squared scale. This skips the second per-instance matrix, and DXC builds on
// Vulkan read DOTS unity_WorldToObject wrongly in the fragment stage, which broke impostor normals and shadow coords.
float3 ImpostorWorldToObjectDir(float3 directionWS){return normalize(mul(directionWS,(float3x3)GetObjectToWorldMatrix()));}
float3 ImpostorWorldToObject(float3 positionWS){
 float4x4 m=GetObjectToWorldMatrix();float3 axis=float3(m[0][0],m[1][0],m[2][0]);
 return mul(positionWS-float3(m[0][3],m[1][3],m[2][3]),(float3x3)m)/dot(axis,axis);
}
float3 ImpostorObjectToWorldNormal(float3 normalOS){return normalize(mul((float3x3)GetObjectToWorldMatrix(),normalOS));}
float3 DecodeNormal(float2 uv){float2 p=uv*2-1;float3 n=float3(p,1-abs(p.x)-abs(p.y));float t=saturate(-n.z);n.xy+=float2(n.x>=0?-t:t,n.y>=0?-t:t);return normalize(n);}
// Impostor tiers (ImpostorTier): each tier draws with the impostor material plus its tier keyword, which only camera
// passes declare. Compiling out what a tier never does also lets the GPU allocate fewer registers for it, so more
// pixels hide fetch latency. Shadow casters, picking, selection and bake captures draw every tier at full detail.
#if defined(_IMPOSTOR_TIER_LOW)
#define IMPOSTOR_TIER_LOW
#elif defined(_IMPOSTOR_TIER_MEDIUM)
#define IMPOSTOR_TIER_MEDIUM
#endif
// Only Medium varies its detail per instance: High is always full detail, Low always the lowest.
#if defined(IMPOSTOR_TIER_MEDIUM)
#define IMPOSTOR_CAMERA_DETAIL
#endif
// Low reads one view, and the self-shadow volume only at the heaviest sun frame.
#if defined(IMPOSTOR_TIER_LOW)
#define IMPOSTOR_SELF_SHADOW_FRAMES 1
#endif
#if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_SHADOW) && !defined(IMPOSTOR_DEPTH_ONLY) && !defined(IMPOSTOR_NORMALS)
#define IMPOSTOR_FORWARD_SELF_SHADOW
// The owned forward pass draws into single-sample targets only, and an exported coverage mask could cost it early depth tests.
#if !defined(IMPOSTOR_OWNED_FORWARD)
#define IMPOSTOR_COVERAGE_MASK
#endif
#include "ImpostorSelfShadowProjection.hlsl"
#endif
// Camera passes and the main light's shadow caster read per-instance view state that ImpostorInstanceState.compute
// wrote once per instance, instead of rebuilding it at every proxy vertex and interpolating ten attribute slots. The
// renderer feature enables the keyword around the views it computed. Every other view (cameras without the feature,
// punctual light shadows, picking, selection, bake captures) keeps the per-vertex path.
#if defined(_IMPOSTOR_INSTANCE_STATE) && defined(DOTS_INSTANCING_ON) && !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(SCENEPICKINGPASS) && !defined(SCENESELECTIONPASS) && !(defined(IMPOSTOR_SHADOW) && defined(_CASTING_PUNCTUAL_LIGHT_SHADOW))
#define IMPOSTOR_USE_STATE
#endif
#if defined(IMPOSTOR_USE_STATE) && defined(IMPOSTOR_TIER_LOW)
#define IMPOSTOR_SINGLE_VARYING
#endif
struct Attributes{float3 positionOS:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
// Use pixel-center rays in every pass. Centroid interpolation moves the ray
// between MSAA samples on internal proxy edges, changing distant coverage when
// the same volume is rasterized using different triangles.
// Conservative depth requires centroid SV_Position on D3D. The independent
// object-space varying remains at pixel center for projection and texture reads.
struct Varyings{linear noperspective centroid float4 positionCS:SV_POSITION;float3 positionOS:TEXCOORD0;
#if defined(IMPOSTOR_SINGLE_VARYING)
// Single View: the only frame's plane hit as (u*W, v*W, W, D), see ImpostorSingleViewVarying.
float4 singleView:TEXCOORD1;
#endif
#if !defined(IMPOSTOR_USE_STATE)
nointerpolation float3 originOS:TEXCOORD1;nointerpolation float3 directionOS:TEXCOORD2;nointerpolation float3 frames:TEXCOORD3;nointerpolation float3 weights:TEXCOORD4;nointerpolation float4 rect0:TEXCOORD5;nointerpolation float4 rect1:TEXCOORD6;nointerpolation float4 rect2:TEXCOORD7;
#if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
nointerpolation float hueVariation:TEXCOORD10;
#endif
nointerpolation float detail:TEXCOORD11;
#ifdef IMPOSTOR_FORWARD_SELF_SHADOW
ImpostorSelfShadowVaryings selfShadow;
#endif
#endif
#if defined(DOTS_INSTANCING_ON)
// The vertex stage's DOTS instance lookup, crossfade in the top byte. See ImpostorSetupFragmentInstance.
nointerpolation uint dotsInstance:TEXCOORD12;
#endif
UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO};

// The fragment stage takes its instance from the vertex stage instead of repeating UNITY_SETUP_INSTANCE_ID per pixel:
// one flat varying replaces a visibility-buffer load at every pixel. It also keeps DXC working: on Vulkan DXC crashes
// on derivatives that follow the setup's branchy static writes, and DXC is what keeps SV_DepthLessEqual, so early depth
// testing, alive.
#if defined(DOTS_INSTANCING_ON)
// Mirrors the DOTS UNITY_SETUP_INSTANCE_ID of UnityInstancing.hlsl without its branches. Impostor batches carry no
// per-instance probe data, so SetupDOTSSHCoeffs always copies the global coefficients, and probe volumes, which read the
// renderer bounds, are unsupported.
void ImpostorSetupFragmentInstanceData(uint dotsInstance){
 unity_SampledDOTSInstanceIndex=dotsInstance&0x00ffffffu;unity_SampledLODCrossfade=int(dotsInstance)>>24;
 SetupDOTSInstanceSelectMasks();UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES();
 unity_DOTS_Sampled_SHAr=real4(unity_DOTS_SHAr);unity_DOTS_Sampled_SHAg=real4(unity_DOTS_SHAg);unity_DOTS_Sampled_SHAb=real4(unity_DOTS_SHAb);
 unity_DOTS_Sampled_SHBr=real4(unity_DOTS_SHBr);unity_DOTS_Sampled_SHBg=real4(unity_DOTS_SHBg);unity_DOTS_Sampled_SHBb=real4(unity_DOTS_SHBb);
 unity_DOTS_Sampled_SHC=real4(unity_DOTS_SHC);unity_DOTS_Sampled_ProbesOcclusion=real4(unity_DOTS_ProbesOcclusion);
}
#define ImpostorSetupFragmentInstance(v) ImpostorSetupFragmentInstanceData((v).dotsInstance)
#else
#define ImpostorSetupFragmentInstance(v) UNITY_SETUP_INSTANCE_ID(v)
#endif

void SelectViewFrames(float3 direction,out float3 frames,out float3 weights){ImpostorSelectFrames(direction,_Frames,frames,weights);}

#if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
// Set while the camera depth texture already holds this frame's impostor depth.
float _ImpostorSceneDepthTest;
#if !defined(IMPOSTOR_OWNED_FORWARD)
#define IMPOSTOR_PRIMED_FORWARD
// Set while URP primes depth: its opaque pass then tests Equal against the prepass and writes no depth.
float _ImpostorDepthPrimed;
#endif
#endif
#if defined(IMPOSTOR_FORWARD_SELF_SHADOW) || defined(IMPOSTOR_PREPASS_TEST)
// Writing per-pixel depth disables hardware early-Z on compilers that drop SV_DepthLessEqual (HLSLcc on Vulkan),
// so hidden impostors would pay for full reconstruction. The proxy's rasterized depth is the nearest the surface
// can be, so a quad is skipped when the farthest scene depth covering it is nearer. Whole quads only, which keeps
// the derivatives of the surviving lanes valid.
bool ImpostorQuadHidden(float sceneDepth,float4 positionCS)
{
 #if UNITY_REVERSED_Z
 float hidden=sceneDepth>positionCS.z?1:0;
 #else
 float hidden=sceneDepth<positionCS.z?1:0;
 #endif
 return hidden>.5&&ddx_fine(hidden)==0&&ddy_fine(hidden)==0&&ddx_fine(ddy_fine(hidden))==0;
}
#endif
#if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
float ImpostorSceneDepth(float4 positionCS)
{
 return LOAD_TEXTURE2D_X(_CameraDepthTexture,uint2(positionCS.xy)).r;
}
// The prepass already wrote the visible surface, so a reconstruction behind it never needs lighting.
bool ImpostorBehindScene(float depth,float sceneDepth)
{
 if(unity_OrthoParams.w>.5)return false;
 return LinearEyeDepth(depth,_ZBufferParams)>LinearEyeDepth(sceneDepth,_ZBufferParams)*1.005+.05;
}
#endif
#if defined(IMPOSTOR_PRIMED_FORWARD)
// The stored depth was reconstructed by another shader variant, so it can differ in its last bits. A match within
// this tolerance is the visible surface; writing the stored value back then passes the Equal test exactly.
#define IMPOSTOR_PRIMED_DEPTH_TOLERANCE 1e-4
bool ImpostorMatchesScene(float depth,float sceneDepth)
{
 if(unity_OrthoParams.w>.5)return abs(depth-sceneDepth)<=IMPOSTOR_PRIMED_DEPTH_TOLERANCE;
 float sceneEye=LinearEyeDepth(sceneDepth,_ZBufferParams);
 return abs(LinearEyeDepth(depth,_ZBufferParams)-sceneEye)<=sceneEye*IMPOSTOR_PRIMED_DEPTH_TOLERANCE;
}
#endif
#if defined(IMPOSTOR_URP_PREPASS)
// Set while the renderer feature draws impostor depth itself, after URP's prepass, against opaque-only depth.
float _ImpostorOwnsPrepass;
#endif
#if defined(IMPOSTOR_PREPASS_TEST)
#if defined(_IMPOSTOR_DEPTH_IMAGE)
// Software early depth test. Starts as the opaque depth; every impostor fragment that survives writes its depth with an
// atomic, so impostors drawn earlier, nearer by the depth bucket order, hide the quads of those behind them before they
// are reconstructed. Hardware early-Z cannot: impostors write per-pixel depth. Races only let more quads through.
// The register follows the colour targets: owner IDs, and normals before them in the depth-normals pass.
#if defined(IMPOSTOR_NORMALS) && defined(_IMPOSTOR_OWNER_ID)
RWTexture2D<uint> _ImpostorDepthImage:register(u2);
#else
RWTexture2D<uint> _ImpostorDepthImage:register(u1);
#endif
#define IMPOSTOR_PREPASS_DEPTH(pixel) asfloat(_ImpostorDepthImage[uint2(pixel)])
#else
TEXTURE2D_X_FLOAT(_ImpostorOpaqueDepth);
#define IMPOSTOR_PREPASS_DEPTH(pixel) LOAD_TEXTURE2D_X(_ImpostorOpaqueDepth,uint2(pixel)).r
#endif
#endif
// Owner IDs (a visibility buffer, after Burns and Hunt 2013). The feature's depth pass writes a per-tree key under
// the hardware depth test, so each pixel ends up holding the key of the tree that won it. Primed forward impostors in
// URP's opaque pass compare keys before reconstructing: the proxy's rasterized depth lies in front of the surface, so
// without them every tree whose card covers a pixel reconstructed it fully, only to fail the depth match afterwards.
#if defined(_IMPOSTOR_OWNER_ID) && (defined(IMPOSTOR_PREPASS_TEST) || defined(IMPOSTOR_PRIMED_FORWARD)) || defined(IMPOSTOR_OWNED_FORWARD)
#define IMPOSTOR_OWNER_ID
// Impostors crossfading with a mesh LOD always shade in URP's opaque pass, which also writes their depth, so
// FillImpostorDepth in ImpostorDepth.shader leaves their pixels out by this bit. Draws keep their crossfade variant in every pass.
#if defined(LOD_FADE_CROSSFADE)
#define IMPOSTOR_OWNER_FADING 0x80000000u
#else
#define IMPOSTOR_OWNER_FADING 0u
#endif
// Never zero, the cleared value that marks pixels no impostor won.
uint ImpostorOwnerKey(){
 #if defined(IMPOSTOR_USE_STATE)
 // The instance's state slot, which both passes read their view from. Hashing the world position instead loaded the
 // instance matrix at every pixel, a dependent load that showed up as 7% of the opaque pass's samples.
 return ((uint)_ImpostorStateOffset+GetDOTSInstanceIndex()+1u)|IMPOSTOR_OWNER_FADING;
 #endif
 // Hashed from the instance's world position, so every pass agrees.
 float4x4 m=GetObjectToWorldMatrix();
 uint key=asuint(m[0][3])*747796405u^asuint(m[1][3])*2891336453u^asuint(m[2][3])*3266489917u;
 key^=key>>16;key*=2246822519u;key^=key>>13;
 return (key&0x7fffffffu)|1u|IMPOSTOR_OWNER_FADING;
}
#endif
// In the owned forward pass, lanes of pixels another tree won only supply the derivatives PrepareView takes, then skip
// every texture read: they would fetch their whole reconstruction only to be discarded.
#if defined(IMPOSTOR_OWNED_FORWARD)
static bool ImpostorSkipLane=false;
#define IMPOSTOR_SKIP_LANE ImpostorSkipLane
#else
#define IMPOSTOR_SKIP_LANE false
#endif
#if defined(IMPOSTOR_OWNER_ID) && (defined(IMPOSTOR_PRIMED_FORWARD) || defined(IMPOSTOR_OWNED_FORWARD))
Texture2D<uint> _ImpostorOwnerId;
bool ImpostorOwnsPixel(float4 positionCS){return _ImpostorOwnerId.Load(int3(positionCS.xy,0))==ImpostorOwnerKey();}
// Whole quads only, like ImpostorQuadHidden, which keeps the derivatives of surviving lanes valid.
bool ImpostorQuadOwnedByOthers(bool owner){
 float other=owner?0:1;
 return other>.5&&ddx_fine(other)==0&&ddy_fine(other)==0&&ddx_fine(ddy_fine(other))==0;
}
#endif
// The Medium tier's detail: 1 where Medium starts, 0 where Low starts, by the screen height LOD selection compares with
// the tier transitions (ImpostorLodSelection: LOD size over distance, times the camera's LOD factor). Set by the world
// renderer: QualitySettings.lodBias.
float _ImpostorLodBias;
float ImpostorDetail(float3 cameraOS)
{
 float factor=abs(UNITY_MATRIX_P[1][1])*.5*(_ImpostorLodBias>0?_ImpostorLodBias:1);
 float height=_ImpostorTierHeights.z*factor*(unity_OrthoParams.w>.5?length(GetObjectToWorldMatrix()[0].xyz)
  :rcp(max(length(cameraOS-_CaptureCenter.xyz),.001)));
 return ImpostorDetailFromHeight(height,_ImpostorTierHeights.x,_ImpostorTierHeights.y);
}

// Set by the renderer feature: 1 while Impostor Normals Mode is disabled.
float _ImpostorFlatNormals;
float4 LoadViewRectangle(float frame)
{
 float4 rectangle=float4(1-2*_Border,1-2*_Border,_Border,_Border);
 if(_HasFrameRectangles>.5)rectangle=LOAD_TEXTURE2D(_FrameRectangles,uint2((uint)frame,0));
 return rectangle;
}

// Per-instance view state, from the varyings or from the instance state buffer.
// Medium keeps only the self-shadow volume's heaviest sun frame once its detail reaches 0, like the instance state
// compute. The weights' sum moves to that frame, so the unshadowed remainder 1-sum stays the same.
float3 ImpostorFocusSunFrames(float3 weights,float detail){return detail<=0?ImpostorHeaviestFrame(weights):weights;}
// Low moves the heaviest frame into the first slot with the whole weight, so its lean paths only ever read slot x. The
// vertex and fragment stages pick with this same function, so they always agree.
void ImpostorKeepHeaviest(inout float3 frames,inout float3 weights){
 float frame=weights.x>=weights.y&&weights.x>=weights.z?frames.x:weights.y>=weights.z?frames.y:frames.z;
 frames=frame;weights=float3(weights.x+weights.y+weights.z,0,0);
}
struct ImpostorInstanceView{float3 originOS,directionOS,frames,weights;float4 rect0,rect1,rect2;float detail,hue;
#if defined(IMPOSTOR_SINGLE_VARYING)
float4 singleView;
#endif
#ifdef IMPOSTOR_FORWARD_SELF_SHADOW
ImpostorSelfShadowVaryings selfShadow;
#endif
};
#if defined(IMPOSTOR_USE_STATE)
// Two uint4 per instance slot, written by ImpostorInstanceState.compute. Weights are rebuilt here from full-precision
// grid positions with the same operations as the per-vertex path, so both paths clip and blend identically.
//   s0.xyz  object-space camera position, or ray direction for parallel views
//   s0.w    view cell (bits 0-14), sun cell (15-29), parallel view (30), sun above the horizon (31)
//   s1      view grid position x, y and detail as floats; sun grid position as two halves
#if defined(IMPOSTOR_SHADOW)
StructuredBuffer<uint4> _ImpostorLightState;
#define IMPOSTOR_STATE_BUFFER _ImpostorLightState
#else
StructuredBuffer<uint4> _ImpostorInstanceState;
#define IMPOSTOR_STATE_BUFFER _ImpostorInstanceState
#endif
#define IMPOSTOR_STATE_PARALLEL (1u<<30)
#define IMPOSTOR_STATE_SUN (1u<<31)
uint ImpostorStateIndex(){return ((uint)_ImpostorStateOffset+GetDOTSInstanceIndex())*2;}
// Every prototype's frame rows, three per frame, written by ImpostorInstanceState.compute. They replace a rectangle fetch
// plus the frame's octahedral decode and basis at every pixel of every view.
StructuredBuffer<float4> _ImpostorFrameTable;
ImpostorFrameRows LoadFrameRows(float frame){
 uint i=((uint)_ImpostorFrameTableOffset+(uint)frame)*3;
 ImpostorFrameRows rows;rows.u=_ImpostorFrameTable[i];rows.v=_ImpostorFrameTable[i+1];rows.d=_ImpostorFrameTable[i+2];
 return rows;
}
// The viewer an instance's state describes, for the quad proxy's orientation.
void LoadInstanceViewer(out float3 originOS,out float3 directionOS){
 uint4 s0=IMPOSTOR_STATE_BUFFER[ImpostorStateIndex()];
 bool parallel=(s0.w&IMPOSTOR_STATE_PARALLEL)!=0;
 originOS=parallel?0:asfloat(s0.xyz);directionOS=parallel?asfloat(s0.xyz):0;
}
void LoadInstanceState(out uint4 s0,out uint4 s1){
 uint index=ImpostorStateIndex();
 s0=IMPOSTOR_STATE_BUFFER[index];s1=IMPOSTOR_STATE_BUFFER[index+1];
}
ImpostorInstanceView LoadInstanceView(uint4 s0,uint4 s1){
 bool parallel=(s0.w&IMPOSTOR_STATE_PARALLEL)!=0;
 ImpostorInstanceView iv=(ImpostorInstanceView)0;
 iv.originOS=parallel?0:asfloat(s0.xyz);iv.directionOS=parallel?asfloat(s0.xyz):0;
 // Camera state already holds the detail-focused weights (ImpostorInstanceState.compute); light state is unfocused.
 // Into locals: DXC (Vulkan) crashes when an out argument is a member of the struct this function returns.
 float3 frames=ImpostorUnpackFrames(s0.w,_Frames),weights=ImpostorCellWeights(asfloat(s1.xy),ImpostorCellUpper(s0.w));
 #if defined(IMPOSTOR_TIER_LOW)
 ImpostorKeepHeaviest(frames,weights);iv.detail=0;
 #elif defined(IMPOSTOR_TIER_MEDIUM)
 iv.detail=asfloat(s1.z);
 #else
 iv.detail=1;
 #endif
 iv.frames=frames;iv.weights=weights;
 // Views without weight are never sampled, and at low detail most instances keep one or two.
 // Views read their rows from the frame table when they are prepared (ImpostorViewRows), which keeps them out of the
 // registers until then.
 #if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
 iv.hue=ImpostorHueSeed(TransformObjectToWorld(float3(0,0,0)));
 #endif
 #ifdef IMPOSTOR_FORWARD_SELF_SHADOW
 // The state compute already kept only the heaviest sun frame where detail reached 0.
 float3 sunFrames=ImpostorUnpackFrames(s0.w>>15,_Frames);
 float3 sunWeights=(s0.w&IMPOSTOR_STATE_SUN)!=0?ImpostorCellWeights(ImpostorUnpackHalves(s1.w),ImpostorCellUpper(s0.w>>15)):0;
 #if defined(IMPOSTOR_TIER_LOW)
 ImpostorKeepHeaviest(sunFrames,sunWeights);
 #endif
 iv.selfShadow.frames=sunFrames;iv.selfShadow.weights=sunWeights;
 #endif
 return iv;
}
#endif
ImpostorInstanceView ImpostorGetView(Varyings v){
 #if defined(IMPOSTOR_USE_STATE)
 uint4 s0,s1;LoadInstanceState(s0,s1);
 return LoadInstanceView(s0,s1);
 #else
 ImpostorInstanceView iv=(ImpostorInstanceView)0;
 iv.originOS=v.originOS;iv.directionOS=v.directionOS;iv.frames=v.frames;iv.weights=v.weights;
 iv.rect0=v.rect0;iv.rect1=v.rect1;iv.rect2=v.rect2;iv.detail=v.detail;
 #if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
 iv.hue=v.hueVariation;
 #endif
 #ifdef IMPOSTOR_FORWARD_SELF_SHADOW
 iv.selfShadow=v.selfShadow;
 #endif
 return iv;
 #endif
}

// Places a corner of the bounding quad, which strips fall back to, on the rectangle that faces the viewer and covers the baked volume's bounding box. The
// rectangle lies on the box's nearest extent towards the viewer, so every view ray reaches it before the surface and
// its depth stays a conservative bound. In perspective the farther part of the box projects smaller than its extent
// on that plane, so the box's half extents across the view still cover it.
float3 ImpostorBillboard(float2 corner,float3 originOS,float3 directionOS){
 float3 center=(_ProxyBoundsMin.xyz+_ProxyBoundsMax.xyz)*.5,extents=max(_ProxyBoundsMax.xyz-_ProxyBoundsMin.xyz,0)*.5;
 // Parallel views (orthographic cameras, directional lights) carry their ray direction; the others their origin.
 float3 toward=dot(directionOS,directionOS)>.5?-directionOS:normalize(originOS-center);
 float3 right,up;FrameBasis(toward,right,up);
 float2 halfSize=float2(dot(abs(right),extents),dot(abs(up),extents))*1.01;
 return center+toward*dot(abs(toward),extents)+right*(corner.x*halfSize.x)+up*(corner.y*halfSize.y);
}
// Strip proxy corners (ImpostorStripLayout, ImpostorProxy.BuildStrips) carry this object-space z plus their row texel and
// (their shadow caster row texel + 1) * IMPOSTOR_STRIP_SHADOW_STRIDE, and their side and top in x and y.
#define IMPOSTOR_STRIP_MARKER 131072.0
#define IMPOSTOR_STRIP_SHADOW_STRIDE 64u
#define IMPOSTOR_STRIP_NONE 0xffffu
// Validation: strips draw their bounding quad instead (ImpostorWorldRenderer.StripFallback).
float _ImpostorStripFallback;
// |P[1][1]| * camera target height, shared by every camera pass of a frame (ImpostorWorldRenderer.DispatchInstanceState).
float _ImpostorProjectionScale;
#if defined(IMPOSTOR_OWNED_FORWARD)
// What the camera target asks of the owned pass's proxies, which must cover every sample of the pixels their trees own.
// x: pixels to grow by, half a pixel on MSAA targets, whose samples reach past the pixel centre the depth pass tested.
// y: share of their depth to move nearer by, where a sample's own depth could fall behind the one stored for its pixel.
float4 _ImpostorOwnedTarget;
#endif
uint ImpostorStripLevel(uint texel){return texel<8u?0u:texel<12u?1u:2u;}
uint ImpostorStripOffset(uint level){return level==0u?0u:level==1u?8u:12u;}
// Rows of each level's mesh, chosen per definition by the bake (ImpostorStripBaker.ChooseRows).
uint ImpostorStripRowCount(uint level){return (uint)(_StripRowCounts[level]+.5);}
// Places a strip proxy corner on its row of the camera-facing card, on the near support plane of ImpostorBillboard. The
// row's edges were baked (ImpostorStripBaker) to enclose everything the impostor can draw from the instance's blend triangle, for the camera distances and screen sizes its level is drawn at. The vertex
// shader checks those bounds: a level drawn at coarser mips than it was baked for reads a coarser level's rows, and
// views nearer than baked, from far below the horizon or from punctual lights draw the bounding quad on the first row.
// Returns false for rows that are empty or unused here; all four corners of such a row agree, so its triangles collapse.
// Rows have one winding, clockwise as the viewer sees them. Instances never mirror: both data paths require a positive
// uniform scale (ImpostorTransformValidation), and Unity flips culling itself for mirrored cameras.
bool ImpostorStripCorner(float3 marker,float3 originOS,float3 directionOS,uint packedCell,out float3 positionOS){
 float3 center=_CaptureCenter.xyz;positionOS=center;
 bool parallel=dot(directionOS,directionOS)>.5;
 float3 toward=parallel?-directionOS:normalize(originOS-center);
 uint code=(uint)(marker.z-IMPOSTOR_STRIP_MARKER+.5);
 uint texel=code%IMPOSTOR_STRIP_SHADOW_STRIDE,shadowTexel=code/IMPOSTOR_STRIP_SHADOW_STRIDE;
 uint level=ImpostorStripLevel(texel);
 bool firstRow=texel==ImpostorStripOffset(level);
 bool fallback=_ImpostorStripFallback>.5||toward.y<_StripElevation;
 #if defined(IMPOSTOR_SHADOW)
 #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
 fallback=true;
 #endif
 // Shadow caster rows are baked for parallel rays at every mip.
 texel=shadowTexel>0u?shadowTexel-1u:IMPOSTOR_STRIP_NONE;
 #else
 float scale=_ImpostorProjectionScale>0?_ImpostorProjectionScale:abs(UNITY_MATRIX_P[1][1])*_ScaledScreenParams.y;
 float distance=length(originOS-center);
 float pixels=_CaptureRadius*scale*(parallel?length(GetObjectToWorldMatrix()[0].xyz):rcp(max(distance,.001)));
 fallback=fallback||(!parallel&&distance<_StripDistances[level]*_CaptureRadius);
 #if defined(IMPOSTOR_OWNED_FORWARD)
 // A pixel in units of the capture radius. The card stands nearer than the center, so it never comes out short.
 float pixel=2/max(pixels,.001);
 #endif
 uint row=texel-ImpostorStripOffset(level);
 [unroll]for(uint i=0;i<2u;i++){
  if(level<2u&&pixels<_StripPixels[level]){level++;texel=row<ImpostorStripRowCount(level)?ImpostorStripOffset(level)+row:IMPOSTOR_STRIP_NONE;}
 }
 #endif
 [branch]if(fallback){positionOS=ImpostorBillboard(marker.xy*2-1,originOS,directionOS);return firstRow;}
 if(texel==IMPOSTOR_STRIP_NONE)return false;
 uint frames=(uint)_Frames,cells=frames-1u,cell=packedCell&16383u,cellX=cell%frames,cellY=cell/frames;
 bool upperHalf=(packedCell&16384u)!=0u;
 uint blendTriangle=(cellY*cells+cellX)*2u+(upperHalf?1u:0u);
 if(toward.y<0)blendTriangle+=cells*cells*2u;
 float4 bounds=LOAD_TEXTURE2D(_StripRows,uint2(texel,blendTriangle));
 if(!(bounds.x<=bounds.y))return false;
 // The card's up axis is the projected FrameBasis up of the triangle's centroid view (ImpostorStripBaker.ReferenceUp).
 float2 middle=float2(cellX,cellY)+(upperHalf?float2(1,2):float2(2,1))/3;
 float3 referenceRight,referenceUp;FrameBasis(HemiDecode(middle/(_Frames-1)),referenceRight,referenceUp);
 float3 up=normalize(referenceUp-toward*dot(referenceUp,toward)),right=cross(toward,up);
 float3 boxCenter=(_ProxyBoundsMin.xyz+_ProxyBoundsMax.xyz)*.5-center,extents=max(_ProxyBoundsMax.xyz-_ProxyBoundsMin.xyz,0)*.5;
 float support=dot(boxCenter,toward)+dot(abs(toward),extents);
 // Rows never need to reach past the bounding quad, which encloses the volume on its own.
 float2 boxOffset=float2(dot(boxCenter,right),dot(boxCenter,up))/_CaptureRadius;
 float2 boxHalf=float2(dot(abs(right),extents),dot(abs(up),extents))*(1.01/_CaptureRadius);
 float2 corner=clamp(float2(marker.x>.5?bounds.y:bounds.x,marker.y>.5?bounds.w:bounds.z),boxOffset-boxHalf,boxOffset+boxHalf);
 #if defined(IMPOSTOR_OWNED_FORWARD)
 corner+=float2(marker.x>.5?1:-1,marker.y>.5?1:-1)*(_ImpostorOwnedTarget.x*pixel);
 #endif
 positionOS=center+toward*support+(right*corner.x+up*corner.y)*_CaptureRadius;
 return true;
}
#if !defined(IMPOSTOR_SHADOW) && !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(SCENEPICKINGPASS) && !defined(SCENESELECTIONPASS)
#define IMPOSTOR_THINNING
// 1 while a Game camera with Far Thinning draws (ImpostorsRendererFeature), 0 otherwise.
float _ImpostorFarThinning;
// A stable random share z of instances is always kept; each other instance vanishes at its own stable distance between
// the prototype's far thinning min and max, so the share kept falls linearly from all to z. Far forests are layered so deeply that most far fragments reconstruct a tree only to
// be hidden. With z at 0 culling drops whole chunks past the max; this test leaves out single instances without CPU work.
// Shadow casters are never thinned.
bool ImpostorThinnedOut(){
 [branch]if(_ImpostorFarThinning<.5||_FarThinning.y<=0)return false;
 float4x4 m=GetObjectToWorldMatrix();float3 origin=float3(m[0][3],m[1][3],m[2][3]);
 uint hash=asuint(origin.x)*2654435761u^asuint(origin.z)*2246822519u^asuint(origin.y)*3266489917u;
 hash^=hash>>15;hash*=2246822519u;hash^=hash>>13;
 float u=(hash&0xffffu)*(1.0/65536);
 [branch]if(u<_FarThinning.z)return false;
 float vanish=lerp(_FarThinning.x,_FarThinning.y,(u-_FarThinning.z)/(1-_FarThinning.z));
 float3 offset=origin-_WorldSpaceCameraPos;
 return dot(offset,offset)>vanish*vanish;
}
#endif
#if defined(IMPOSTOR_SINGLE_VARYING)
// The Low tier's plane hit, from the vertex stage. With q the unnormalized ray (P-O for perspective, the view
// direction for parallel rays), W=dot(q,d) and D=d.w-dot(origin,d): the hit is origin+q*D/W, and W, D and uv*W are all
// affine in the proxy position P, so perspective-correct interpolation reproduces them exactly. One divide per pixel
// then replaces the frame rows' fetch, which waited on the state, and the ray-plane setup. Lowest detail skips the
// parallax correction, which is the only other use of the rows. Low tier only, where every instance reads one view.
float4 ImpostorSingleViewVarying(float3 positionOS){
 uint4 s0,s1;LoadInstanceState(s0,s1);
 float3 weights=ImpostorCellWeights(asfloat(s1.xy),ImpostorCellUpper(s0.w)),frames=ImpostorUnpackFrames(s0.w,_Frames);
 ImpostorKeepHeaviest(frames,weights);
 ImpostorFrameRows rows=LoadFrameRows(frames.x);
 bool parallel=(s0.w&IMPOSTOR_STATE_PARALLEL)!=0;
 float3 q=parallel?asfloat(s0.xyz):positionOS-asfloat(s0.xyz);
 float3 origin=parallel?positionOS-q*(_CaptureRadius*4):asfloat(s0.xyz);
 float w=dot(q,rows.d.xyz),d=rows.d.w-dot(origin,rows.d.xyz);
 float2 uv=ImpostorFrameUV(rows,origin+q*(d/w));
 return float4(uv*w,w,d);
}
#endif
float4 ImpostorProxyToHClip(float3 positionOS){
 float4 positionCS=TransformObjectToHClip(positionOS);
 #if defined(IMPOSTOR_OWNED_FORWARD)
 #if UNITY_REVERSED_Z
 positionCS.z=lerp(positionCS.z,positionCS.w,_ImpostorOwnedTarget.y*saturate(positionCS.z/positionCS.w));
 #else
 positionCS.z-=_ImpostorOwnedTarget.y*(positionCS.w-positionCS.z)*saturate(positionCS.z/positionCS.w*.5+.5);
 #endif
 #endif
 return positionCS;
}
Varyings Vert(Attributes v){
 Varyings o=(Varyings)0;UNITY_SETUP_INSTANCE_ID(v);UNITY_TRANSFER_INSTANCE_ID(v,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
 #if defined(IMPOSTOR_THINNING)
 // Every vertex of a thinned tree lands on one point, so its triangles are culled before rasterization.
 [branch]if(ImpostorThinnedOut())return o;
 #endif
 #if defined(DOTS_INSTANCING_ON)
 o.dotsInstance=GetDOTSInstanceIndex()|((uint)GetDOTSInstanceCrossfadeSnorm8()<<24);
 #endif
 // Every proxy vertex is a strip corner (ImpostorProxy.BuildStrips); its marker is replaced by its place on the card.
 #if defined(IMPOSTOR_USE_STATE)
 {
  float3 originOS,directionOS;LoadInstanceViewer(originOS,directionOS);
  float3 corner;
  if(!ImpostorStripCorner(v.positionOS,originOS,directionOS,IMPOSTOR_STATE_BUFFER[ImpostorStateIndex()].w&32767u,corner)){o.positionCS=0;return o;}
  o.positionOS=corner;o.positionCS=ImpostorProxyToHClip(corner);
  #if defined(IMPOSTOR_SINGLE_VARYING)
  o.singleView=ImpostorSingleViewVarying(corner);
  #endif
 }
 #ifdef IMPOSTOR_SHADOW
 o.positionCS=ApplyShadowClamping(o.positionCS);
 #endif
 return o;
 #else
 #if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
 o.hueVariation=ImpostorHueSeed(TransformObjectToWorld(float3(0,0,0)));
 #endif
  float3 cameraOS=ImpostorWorldToObject(_WorldSpaceCameraPos);
 float3 direction=normalize(cameraOS-_CaptureCenter.xyz);
 o.originOS=cameraOS;o.directionOS=0;
 if(unity_OrthoParams.w>.5){direction=ImpostorWorldToObjectDir(UNITY_MATRIX_V[2].xyz);o.directionOS=-direction;}
 #ifdef IMPOSTOR_SHADOW
 #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
 o.originOS=ImpostorWorldToObject(_LightPosition);o.directionOS=0;
 direction=normalize(o.originOS-_CaptureCenter.xyz);
 #else
 direction=ImpostorWorldToObjectDir(_LightDirection);o.directionOS=-direction;
 #endif
 #endif
 #ifdef IMPOSTOR_DEBUG_CAPTURE
 direction=ImpostorWorldToObjectDir(_BakeDirectionWS);o.directionOS=-direction;
 #endif
 {
  float stripCell,stripUpper;float2 stripFraction;ImpostorSelectCell(direction,_Frames,stripCell,stripUpper,stripFraction);
  float3 corner;
  if(!ImpostorStripCorner(v.positionOS,o.originOS,o.directionOS,ImpostorPackCell(stripCell,stripUpper),corner)){Varyings collapsed=(Varyings)0;return collapsed;}
  o.positionOS=corner;o.positionCS=ImpostorProxyToHClip(corner);
 }
 #ifdef IMPOSTOR_SHADOW
 o.positionCS=ApplyShadowClamping(o.positionCS);
 #endif
 #ifdef IMPOSTOR_DEBUG_CAPTURE
 o.positionCS=mul(_BakeViewProjection,float4(TransformObjectToWorld(o.positionOS),1));
 #endif
 // DXC (Vulkan) crashes when an out argument is a member of the struct this function returns, so select into locals.
 float3 frames,weights;SelectViewFrames(direction,frames,weights);o.frames=frames;o.weights=weights;
 o.detail=1;
 #if defined(IMPOSTOR_TIER_MEDIUM)
 o.detail=ImpostorDetail(cameraOS);
 o.weights=FocusViewFrames(o.weights,o.detail);
 #elif defined(IMPOSTOR_TIER_LOW)
 o.detail=0;
 ImpostorKeepHeaviest(frames,weights);o.frames=frames;o.weights=weights;
 #endif
 o.rect0=LoadViewRectangle(o.frames.x);o.rect1=LoadViewRectangle(o.frames.y);o.rect2=LoadViewRectangle(o.frames.z);
 #ifdef IMPOSTOR_FORWARD_SELF_SHADOW
 o.selfShadow=BuildSelfShadowVaryings();
 #if defined(IMPOSTOR_TIER_MEDIUM)
 o.selfShadow.weights=ImpostorFocusSunFrames(o.selfShadow.weights,o.detail);
 #elif defined(IMPOSTOR_TIER_LOW)
 {float3 sunFrames=o.selfShadow.frames,sunWeights=o.selfShadow.weights;ImpostorKeepHeaviest(sunFrames,sunWeights);
  o.selfShadow.frames=sunFrames;o.selfShadow.weights=sunWeights;}
 #endif
 #endif
 return o;
 #endif
}
struct Hit{float3 positionOS,normalOS;half3 albedo,emission;half4 reflectance;half coverage,outputCoverage,ao,smoothness;
#if defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
float3 geometricNormalOS;half metallic,specularWorkflow;
#endif
};
// Per-view state lives in this struct and the views are expanded by hand: arrays indexed in loops with
// conditional writes compile to indexable temps, which HLSLcc turns into function-scope arrays that NVIDIA
// keeps in per-thread scratch memory. That made every fragment several times more expensive.
// rowU and rowV are the frame rows' u and v, which the parallax correction reuses.
struct ImpostorView{float frame,weight;float2 uv,uvDx,uvDy,corrected;float4 rowU,rowV;float denominator,time;half4 color;float hitTime,valid,coverageScale;};
// A view's rows: from the frame table with instance state, otherwise rebuilt from the rectangle the vertex stage loaded.
ImpostorFrameRows ImpostorViewRows(float frame,float4 rect){
 #if defined(IMPOSTOR_USE_STATE)
 return LoadFrameRows(frame);
 #else
 return ImpostorBuildFrameRows(frame,rect,_Frames,_CaptureCenter.xyz,_CaptureRadius);
 #endif
}
// The baker keeps each mip's alpha-test coverage, but a frame only a few texels across cannot hold a partial silhouette:
// at a 0.5 cutoff its 2x2 and 1x1 levels round a 40% tree down to nothing, so forests of one or two pixel trees lost
// close to half their canopy and turned see-through. Coverage reads stop at the mip where a frame still spans this
// many texels. A smaller tree then point-samples its silhouette instead of averaging it away, which keeps the forest's
// coverage right on average. Shading attributes keep the full mip chain.
#define IMPOSTOR_COVERAGE_TEXELS 16
// Width of the base array, queried once per fragment: the compiler kept one size query per view.
// The atlas width cancels: a footprint of f texels on a w-texel atlas is f/w in UV units, and the scale is w/(T*f).
float ImpostorCoverageGradientScale(float2 uvDx,float2 uvDy){
 return min(1,1/(IMPOSTOR_COVERAGE_TEXELS*max(max(length(uvDx),length(uvDy)),1e-10)));
}
ImpostorView PrepareViewRows(float frame,float weight,ImpostorFrameRows rows,float3 origin,float3 ray){
 ImpostorView view=(ImpostorView)0;view.frame=frame;view.weight=weight;view.rowU=rows.u;view.rowV=rows.v;
 float denominator=dot(ray,rows.d.xyz);view.denominator=abs(denominator)<.0001?-.0001:denominator;
 view.time=(rows.d.w-dot(origin,rows.d.xyz))/view.denominator;
 view.uv=ImpostorFrameUV(rows,origin+ray*view.time);
 view.uvDx=ddx(view.uv);view.uvDy=ddy(view.uv);
 view.coverageScale=ImpostorCoverageGradientScale(view.uvDx,view.uvDy);
 return view;
}
#if defined(IMPOSTOR_SINGLE_VARYING)
// rayLength: |P-O| for perspective rays, 1 for parallel ones, whose q is already a unit vector.
ImpostorView PrepareSingleView(float frame,float weight,float4 hit,float rayLength){
 ImpostorView view=(ImpostorView)0;view.frame=frame;view.weight=weight;
 float denominator=hit.z/rayLength;view.denominator=abs(denominator)<.0001?-.0001:denominator;
 view.time=hit.w/view.denominator;
 view.uv=hit.xy/hit.z;
 view.uvDx=ddx(view.uv);view.uvDy=ddy(view.uv);
 view.coverageScale=ImpostorCoverageGradientScale(view.uvDx,view.uvDy);
 return view;
}
#endif
ImpostorView PrepareView(float frame,float weight,float4 rect,float3 origin,float3 ray){
 return PrepareViewRows(frame,weight,ImpostorViewRows(frame,rect),origin,ray);
}
#if defined(IMPOSTOR_COVERAGE_MASK)
// Like URP's SharpenAlphaStrict, coverage ramps across fwidth(alpha) around the cutoff. A tree a pixel or two wide
// point-samples its silhouette, so alpha jumps between 0 and 1 within a quad and fwidth reaches 2: an opaque pixel
// then kept only three quarters of its samples, and distant forests faded towards the sky as MSAA rose. The ramp is
// limited to half the distance from the cutoff to 0 or 1, so noisy alpha stays close to the alpha test's coverage while
// smooth silhouettes still get their antialiased edge.
half ImpostorSharpenCoverage(half alpha,half cutoff){
 half ramp=clamp(fwidth(alpha),.0001,max(min(cutoff,1-cutoff),.0001));
 return saturate((alpha-cutoff)/ramp+.5);
}
#endif
void SampleView(inout ImpostorView view,float3 origin,float3 ray,float detail,inout Hit h,inout float nearestHit){
 // A frame with exactly zero barycentric weight cannot affect coverage,
 // attributes or depth. Derivatives were taken above the branch, so skip its reads.
 [branch]if(view.weight<=0||IMPOSTOR_SKIP_LANE)return;
 // Depth and colour share the coverage mip limit, so a silhouette and its depth come from the same level.
 float2 coverageDx=view.uvDx*view.coverageScale,coverageDy=view.uvDy*view.coverageScale;
 float depth=SAMPLE_TEXTURE2D_ARRAY_GRAD(_DepthArray,sampler_PointClamp,view.uv,view.frame,coverageDx*.5,coverageDy*.5).r;
 // At zero detail the first depth read doubles as the surface depth and parallax is skipped. Medium and Low never
 // correct parallax, so their shaders hold none of it.
 float2 uv=view.uv;float surfaceDepth=depth;
 #if !defined(IMPOSTOR_TIER_MEDIUM) && !defined(IMPOSTOR_TIER_LOW)
 [branch]if(detail>0){
  float t=view.time+((depth*2-1)*_CaptureRadius)/view.denominator;
  float3 x=origin+ray*t;
  float2 corrected=float2(dot(x,view.rowU.xyz)+view.rowU.w,dot(x,view.rowV.xyz)+view.rowV.w);
  uv=lerp(uv,corrected,detail);
  // Depth at the corrected colour sample reconstructs that surface, rather than
  // the unrelated texel used to calculate the single UV correction.
  surfaceDepth=SAMPLE_TEXTURE2D_ARRAY_GRAD(_DepthArray,sampler_PointClamp,uv,view.frame,coverageDx*.5,coverageDy*.5).r;
 }
 #endif
 view.color=SAMPLE_TEXTURE2D_ARRAY_GRAD(_BaseArray,sampler_BaseArray,uv,view.frame,coverageDx,coverageDy);
 view.valid=all(uv>=_Border)&&all(uv<=1-_Border)&&depth>0.00002&&surfaceDepth>0.00002?1:0;
 view.hitTime=view.time+((surfaceDepth*2-1)*_CaptureRadius)/view.denominator;
 view.corrected=uv;
 float score=view.weight*view.color.a*view.valid;
 h.coverage+=score;
 if(score>.05)nearestHit=min(nearestHit,view.hitTime);
}
void AccumulateView(ImpostorView view,float surfaceFocus,float nearestHit,float tolerance,inout Hit h,inout float weight,inout float distance,inout float surfaceWeight){
 [branch]if(view.weight<=0||IMPOSTOR_SKIP_LANE)return;
 half4 c=view.color;
 // Preserve barycentric coverage, while avoiding colour/normal averages between
 // foreground needles and unrelated branches behind them.
 float confidence=exp2(-max(0,view.hitTime-nearestHit)/max(.001,tolerance));
 float w=view.weight*c.a*view.valid*confidence;
 h.albedo+=c.rgb*w;
 #if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_DEPTH_ONLY)
 // Standard shadow casting also needs the reconstructed normal for URP bias.
 float sw=surfaceFocus*confidence;
 [branch]if(sw>0){
 half4 s=SAMPLE_TEXTURE2D_ARRAY_GRAD(_SurfaceArray,sampler_SurfaceArray,view.corrected,view.frame,view.uvDx,view.uvDy);
 h.normalOS+=DecodeNormal(s.rg)*sw;h.ao+=s.b*sw;h.smoothness+=s.a*sw;surfaceWeight+=sw;
 #if defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
 half4 material=SAMPLE_TEXTURE2D_ARRAY_GRAD(_MaterialDataArray,sampler_MaterialDataArray,view.corrected,view.frame,view.uvDx,view.uvDy);
 h.geometricNormalOS+=DecodeNormal(material.rg)*sw;h.metallic+=material.b*sw;h.specularWorkflow+=material.a*sw;
 #endif
 #if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
 [branch]if(_HasUniformReflectance<.5)h.reflectance+=SAMPLE_TEXTURE2D_ARRAY_GRAD(_ReflectanceArray,sampler_ReflectanceArray,view.corrected,view.frame,view.uvDx,view.uvDy)*sw;
 #endif
 }
 #if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
 [branch]if(_HasEmission>.5)h.emission+=SAMPLE_TEXTURE2D_ARRAY_GRAD(_EmissionArray,sampler_EmissionArray,view.corrected,view.frame,view.uvDx,view.uvDy).rgb*w;
 #endif
 #endif
 distance+=view.hitTime*w;weight+=w;
}
// The view ray through a proxy point and the distance along it where reconstruction starts. Strip cards and the bounding
// quad lie on the bounding box's near support plane, in front of the whole volume, and strip rows were baked to drop
// every ray that misses the volume (BakeStrips.compute), so rays start on the proxy.
float2 ImpostorViewRay(float3 positionOS,ImpostorInstanceView iv,out float3 origin,out float3 ray){
 origin=iv.originOS;ray=normalize(positionOS-origin);
 if(dot(iv.directionOS,iv.directionOS)>.5){ray=iv.directionOS;origin=positionOS-ray*(_CaptureRadius*4);}
 return float2(dot(positionOS-origin,ray),1e20);
}
Hit Reconstruct(float3 positionOS,ImpostorInstanceView iv){
 float3 origin,ray;
 float2 proxyInterval=ImpostorViewRay(positionOS,iv,origin,ray);
 positionOS=origin+ray*max(proxyInterval.x,0);
 Hit h=(Hit)0;float weight=0;float distance=0;float nearestHit=1e20;
 ImpostorView view0=(ImpostorView)0,view1=(ImpostorView)0,view2=(ImpostorView)0;
 // A view without weight is skipped whole. Weights belong to the instance, so every lane of a pixel quad takes the same
 // branch and the derivatives inside PrepareView stay defined. In the pit this saved about 5% of the GPU frame.
 #if defined(IMPOSTOR_TIER_LOW)
 // Low: the heaviest view alone, which ImpostorKeepHeaviest put in the first slot.
 #if defined(IMPOSTOR_SINGLE_VARYING)
 view0=PrepareSingleView(iv.frames.x,iv.weights.x,iv.singleView,dot(iv.directionOS,iv.directionOS)>.5?1:proxyInterval.x);
 #else
 view0=PrepareView(iv.frames.x,iv.weights.x,iv.rect0,origin,ray);
 #endif
 SampleView(view0,origin,ray,0,h,nearestHit);
 #else
 [branch]if(iv.weights.x>0)view0=PrepareView(iv.frames.x,iv.weights.x,iv.rect0,origin,ray);
 [branch]if(iv.weights.y>0)view1=PrepareView(iv.frames.y,iv.weights.y,iv.rect1,origin,ray);
 [branch]if(iv.weights.z>0)view2=PrepareView(iv.frames.z,iv.weights.z,iv.rect2,origin,ray);
 SampleView(view0,origin,ray,iv.detail,h,nearestHit);
 SampleView(view1,origin,ray,iv.detail,h,nearestHit);
 SampleView(view2,origin,ray,iv.detail,h,nearestHit);
 #endif
 float tolerance=max(_CaptureRadius*.08,(length(ddx(positionOS))+length(ddy(positionOS)))*2);
 // Resolve coverage before fetching surface attributes. Explicit gradients and
 // the depth tolerance are already available for every quad lane before clip.
 // Single-sample targets clip at the cutoff. Hardware alpha-to-coverage is off: on a single-sample target GPUs dither
 // by alpha, which drew distant forests as a checkerboard, and on MSAA targets overlapping trees of similar alpha all
 // cover the same samples, so a dense forest stayed see-through. Colour passes on MSAA targets instead keep sharpened
 // coverage and write it as a sample mask decorrelated per tree (ImpostorSampleMask).
 #if defined(IMPOSTOR_COVERAGE_MASK)
 [branch]if(IsAlphaToMaskAvailable()){h.outputCoverage=ImpostorSharpenCoverage(h.coverage,_Cutoff);clip(h.outputCoverage-.0001);}
 else{clip(h.coverage-_Cutoff);h.outputCoverage=1;}
 #elif defined(IMPOSTOR_OWNED_FORWARD)
 // Owning the pixel already decided its visibility at the cutoff, so only lanes without any colour leave here: those of
 // pixels other trees own, and empty ones. Another shader variant decided it, whose coverage can differ in its last bits.
 clip(h.coverage-.02);h.outputCoverage=1;
 #else
 clip(h.coverage-_Cutoff);h.outputCoverage=1;
 #endif
 // Keep helper lanes alive through UV and coverage derivatives. Discarding
 // proxy misses earlier makes alpha-to-coverage unstable at small tree edges.
 clip(proxyInterval.y-max(proxyInterval.x,0));
 // Normal, AO and reflectance change slowly between neighbouring views, so read them only from
 // frames near the strongest one. Weights reach zero continuously, so a frame leaves without a pop.
 #if defined(IMPOSTOR_TIER_LOW)
 float3 surfaceFocus=float3(view0.weight*view0.color.a*view0.valid*(1-IMPOSTOR_FRAME_FOCUS),0,0);
 #else
 float3 frameScores=float3(view0.weight*view0.color.a*view0.valid,view1.weight*view1.color.a*view1.valid,view2.weight*view2.color.a*view2.valid);
 float3 surfaceFocus=max(frameScores-max(frameScores.x,max(frameScores.y,frameScores.z))*IMPOSTOR_FRAME_FOCUS,0);
 #endif
 #if defined(IMPOSTOR_NORMALS)
 // At the lowest detail the depth-normals pass writes a normal facing the viewer and skips the surface fetches. Such
 // trees span only a few SSAO samples, and in the valley views the image did not change; the pit's GPU frame fell
 // by 0.8 ms. Lit passes keep the baked normals. With Impostor Normals Mode disabled, every impostor that URP's own
 // prepass draws does the same (_ImpostorFlatNormals).
 bool flatNormal=iv.detail<=0||_ImpostorFlatNormals>.5;
 if(flatNormal)surfaceFocus=0;
 #endif
 float surfaceWeight=0;
 AccumulateView(view0,surfaceFocus.x,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 #if !defined(IMPOSTOR_TIER_LOW)
 AccumulateView(view1,surfaceFocus.y,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 AccumulateView(view2,surfaceFocus.z,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 #endif
 float inv=rcp(max(weight,.00001));h.albedo*=inv;
 #if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_DEPTH_ONLY)
 float surfaceInv=rcp(max(surfaceWeight,.00001));
 h.normalOS=normalize(h.normalOS+float3(0,0,.000001));
 #if defined(IMPOSTOR_NORMALS)
 if(flatNormal)h.normalOS=-ray;
 #endif
 h.ao*=surfaceInv;h.smoothness*=surfaceInv;h.reflectance*=surfaceInv;h.emission*=inv;
 #if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
 if(_HasUniformReflectance>.5)h.reflectance=_UniformReflectance;
 #endif
 #if defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
 h.geometricNormalOS=normalize(h.geometricNormalOS+float3(0,0,.000001));h.metallic*=surfaceInv;h.specularWorkflow*=surfaceInv;
 h.normalOS=normalize(lerp(h.geometricNormalOS,h.normalOS,_NormalStrength)+float3(0,0,.000001));
 #endif
 #endif
 // A conservative proxy's front face must remain ahead of the reconstructed hit.
 distance=max(distance*inv,dot(positionOS-origin,ray));
 float3 relative=origin-_CaptureCenter.xyz;float b=dot(relative,ray);float exitDistance=-b+sqrt(max(0,b*b-dot(relative,relative)+_CaptureRadius*_CaptureRadius));
 distance=min(distance,max(exitDistance,dot(positionOS-origin,ray)));
 float3 safeRay=ray+float3(abs(ray.x)<1e-6?1e-6:0,abs(ray.y)<1e-6?1e-6:0,abs(ray.z)<1e-6?1e-6:0);
 float3 a=(_BoundsMin.xyz-origin)/safeRay,boundsExit=(_BoundsMax.xyz-origin)/safeRay;
 float3 farTimes=max(a,boundsExit);
 if(any(_BoundsMax.xyz>_BoundsMin.xyz))distance=min(distance,min(farTimes.x,min(farTimes.y,farTimes.z)));
 h.positionOS=origin+ray*distance;return h;
}
#if defined(_IMPOSTOR_SUBSURFACE) && defined(IMPOSTOR_FORWARD_SELF_SHADOW)
// Source foliage graphs can add sun transmission through Emission. Capture omits
// light-dependent terms, so evaluate a matching view-dependent lobe here: GGX of
// the angle between the view ray and the direction towards the sun. It uses the
// same main light, cookie, layer and shadow/baked visibility as URP's direct term.
half3 ImpostorSubsurface(InputData data,SurfaceData surface,half3 albedo){
 AmbientOcclusionFactor aoFactor=CreateAmbientOcclusionFactor(data,surface,false);
 Light light=GetMainLight(data,CalculateShadowMask(data),aoFactor,true,false);
 float3 transmitted=data.bakedGI*_SubsurfaceScatteringAmbient;
 // Like UniversalFragmentPBR, test layers only when enabled: otherwise the mask is unset.
 #if defined(_LIGHT_LAYERS)
 [branch]if(IsMatchingLightLayer(light.layerMask,GetMeshRenderingLayer()))
 #endif
 {
  float cosine=saturate(-dot(light.direction,data.viewDirectionWS));
  float a2=_SubsurfaceScatteringRoughness*_SubsurfaceScatteringRoughness;
  float d=(cosine*a2-cosine)*cosine+1;
  float lobe=INV_PI*a2/(d*d+1e-7);
  transmitted+=light.color*(light.distanceAttenuation*light.shadowAttenuation*lobe*_SubsurfaceScatteringStrength);
 }
 return min(albedo*_SubsurfaceScatteringTint.rgb*transmitted,HALF_MAX);
}
#endif
#if defined(IMPOSTOR_COVERAGE_MASK)
#define IMPOSTOR_COVERAGE_OUTPUT ,out uint coverageMask:SV_Coverage
// Covers round(coverage * 8) of eight sample bits as one run, rotated by a hash of the tree and pixel. Any target with
// up to eight samples gets about the right share, and trees overlapping in a pixel fill different samples.
uint ImpostorSampleMask(float coverage,float2 pixel){
 uint run=(uint)round(saturate(coverage)*8);
 uint bits=(1u<<run)-1u;
 float3 originWS=TransformObjectToWorld(float3(0,0,0));
 uint seed=asuint(originWS.x)*747796405u^asuint(originWS.z)*2891336453u^((uint)pixel.x*73856093u)^((uint)pixel.y*19349663u);
 seed^=seed>>16;seed*=2246822519u;seed^=seed>>13;
 uint rotation=seed&7u;
 return ((bits<<rotation)|(bits>>((8u-rotation)&7u)))&255u;
}
#else
#define IMPOSTOR_COVERAGE_OUTPUT
#endif
#if UNITY_REVERSED_Z
#define IMPOSTOR_DEPTH SV_DepthLessEqual
#else
#define IMPOSTOR_DEPTH SV_DepthGreaterEqual
#endif
#if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PREPASS_TEST) && defined(IMPOSTOR_NORMALS)
#define IMPOSTOR_COLOR_OUTPUT out float4 color:SV_Target0,out uint owner:SV_Target1
#elif defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PREPASS_TEST)
// The depth-only pass has no colour target of its own, so the owner key takes its slot.
#define IMPOSTOR_COLOR_OUTPUT out uint owner:SV_Target
#else
#define IMPOSTOR_COLOR_OUTPUT out float4 color:SV_Target
#endif
#if defined(IMPOSTOR_OWNED_FORWARD)
#define IMPOSTOR_DEPTH_OUTPUT
#else
#define IMPOSTOR_DEPTH_OUTPUT ,out float depth:IMPOSTOR_DEPTH
#endif
void Frag(Varyings v,IMPOSTOR_COLOR_OUTPUT IMPOSTOR_DEPTH_OUTPUT IMPOSTOR_COVERAGE_OUTPUT){
 #if defined(IMPOSTOR_OWNED_FORWARD)
 float depth;
 #endif
 #if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PREPASS_TEST)
 #if !defined(IMPOSTOR_NORMALS)
 float4 color;
 #endif
 owner=0;
 #endif
 #if defined(IMPOSTOR_COVERAGE_MASK)
 coverageMask=~0u;
 #endif
 ImpostorSetupFragmentInstance(v);UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
 #if defined(IMPOSTOR_USE_STATE)
 // Issued before the early tests, so the state's latency overlaps theirs instead of following it.
 uint4 state0,state1;LoadInstanceState(state0,state1);
 #endif
 #if defined(IMPOSTOR_URP_PREPASS)
 [branch]if(_ImpostorOwnsPrepass>.5){color=0;depth=v.positionCS.z;discard;return;}
 #endif
 #if defined(IMPOSTOR_OWNED_FORWARD)
 bool ownsPixel=ImpostorOwnsPixel(v.positionCS);
 if(ImpostorQuadOwnedByOthers(ownsPixel)){color=0;discard;return;}
 ImpostorSkipLane=!ownsPixel;
 #elif defined(IMPOSTOR_FORWARD_SELF_SHADOW)
 float sceneDepth=0;
 #if defined(IMPOSTOR_PRIMED_FORWARD)
 bool primed=_ImpostorDepthPrimed>.5;
 #else
 bool primed=false;
 #endif
 #if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PRIMED_FORWARD)
 bool ownsPixel=true;
 #endif
 [branch]if(_ImpostorSceneDepthTest>.5||primed){
  sceneDepth=ImpostorSceneDepth(v.positionCS);
  #if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PRIMED_FORWARD)
  // A quad that no lane owns includes every quad behind the scene depth, so the owner test replaces the depth test. Its
  // fetch then overlaps the scene depth fetch instead of waiting behind it.
  [branch]if(primed){
   ownsPixel=ImpostorOwnsPixel(v.positionCS);
   if(ImpostorQuadOwnedByOthers(ownsPixel)){color=0;depth=v.positionCS.z;discard;return;}
  }
  else
  #endif
  if(ImpostorQuadHidden(sceneDepth,v.positionCS)){color=0;depth=v.positionCS.z;discard;return;}
 }
 #endif
 #if defined(IMPOSTOR_PREPASS_TEST)
 [branch]if(ImpostorQuadHidden(IMPOSTOR_PREPASS_DEPTH(v.positionCS.xy),v.positionCS)){color=0;depth=v.positionCS.z;discard;return;}
 #endif
 #if defined(IMPOSTOR_USE_STATE)
 ImpostorInstanceView iv=LoadInstanceView(state0,state1);
 #if defined(IMPOSTOR_SINGLE_VARYING)
 iv.singleView=v.singleView;
 #endif
 #else
 ImpostorInstanceView iv=ImpostorGetView(v);
 #endif
 Hit h=Reconstruct(v.positionOS,iv);
 #if defined(LOD_FADE_CROSSFADE)
 LODFadeCrossFade(v.positionCS);
 #endif
 half outputCoverage=h.outputCoverage;
 float3 ws=TransformObjectToWorld(h.positionOS);
 #if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_DEPTH_ONLY)
 float3 normal=ImpostorObjectToWorldNormal(h.normalOS);
 #endif
 float4 cs=TransformWorldToHClip(ws);
 #ifdef IMPOSTOR_SHADOW
 #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
 float3 shadowLightDirection=normalize(_LightPosition-ws);
 #else
 float3 shadowLightDirection=_LightDirection;
 #endif
 cs=ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(ws,normal,shadowLightDirection)));
 #endif
 #ifdef IMPOSTOR_DEBUG_CAPTURE
 cs=mul(_BakeViewProjection,float4(ws,1));
 #endif
 depth=cs.z/cs.w;
 #if UNITY_REVERSED_Z
 depth=min(depth,v.positionCS.z);
 #else
 depth=max(depth,v.positionCS.z);
 #endif
 #if defined(IMPOSTOR_PREPASS_TEST) && defined(_IMPOSTOR_DEPTH_IMAGE)
 // Depth passes clip at the cutoff and draw into single-sample targets, so a surviving fragment covers its whole pixel.
 // Its depth is never nearer than its card (above), so a card behind the stored depth can only hide surfaces behind it.
 #if UNITY_REVERSED_Z
 InterlockedMax(_ImpostorDepthImage[uint2(v.positionCS.xy)],asuint(depth));
 #else
 InterlockedMin(_ImpostorDepthImage[uint2(v.positionCS.xy)],asuint(depth));
 #endif
 #endif
 #if defined(IMPOSTOR_DEBUG_CAPTURE)
 color=float4(h.albedo,h.coverage);
 return;
 #elif defined(SCENEPICKINGPASS)
 color=unity_SelectionID;return;
 #elif defined(SCENESELECTIONPASS)
 color=float4(_ObjectId,_PassValue,1,1);return;
 #elif defined(IMPOSTOR_DEPTH_ONLY)
 #if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PREPASS_TEST)
 owner=ImpostorOwnerKey();
 #endif
 color=float4(0,0,0,outputCoverage);return;
 #elif defined(IMPOSTOR_NORMALS)
 #if defined(IMPOSTOR_OWNER_ID) && defined(IMPOSTOR_PREPASS_TEST)
 owner=ImpostorOwnerKey();
 #endif
 #if defined(_GBUFFER_NORMALS_OCT)
 float2 octNormal=PackNormalOctQuadEncode(normal);color=half4(PackFloat2To888(saturate(octNormal*.5+.5)),outputCoverage);
 #else
 color=half4(normal,outputCoverage);
 #endif
 return;
 #elif defined(IMPOSTOR_SHADOW)
 color=float4(0,0,0,outputCoverage);return;
 #else

 #if defined(IMPOSTOR_OWNED_FORWARD)
 // Owning the pixel means this reconstruction won it in the depth pass, so it is the visible surface.
 if(!ownsPixel){color=0;discard;return;}
 #else
 #if defined(IMPOSTOR_PRIMED_FORWARD)
 [branch]if(primed){
  #if defined(IMPOSTOR_OWNER_ID)
  // Lanes of a quad that kept running for a neighbour still lose to the owner of their own pixel.
  if(!ownsPixel){color=0;discard;return;}
  #endif
  if(!ImpostorMatchesScene(depth,sceneDepth)){color=0;discard;return;}
  depth=sceneDepth;
 }
 else
 #endif
 [branch]if(_ImpostorSceneDepthTest>.5&&ImpostorBehindScene(depth,sceneDepth)){color=0;discard;return;}
 #endif
 InputData data=(InputData)0;
 data.positionWS=ws;data.positionCS=cs;data.normalWS=normal;
 data.viewDirectionWS=GetWorldSpaceNormalizeViewDir(ws);
 data.bakedGI=SampleSH(normal);data.shadowMask=1;
 #if defined(_ADDITIONAL_LIGHTS_VERTEX)
 data.vertexLighting=VertexLighting(ws,normal);
 #endif
 // The reconstructed surface is only as precise as the blended, compressed depth views,
 // so it can sit behind the depth the impostor casts. Look up cascaded shadows from a
 // point moved towards the light by a fraction of the capture radius to avoid acne.
 // Screen-space shadows are looked up at this pixel, so they take the surface itself.
 float3 shadowOffsetOS=MainLightScreenShadowsAvailable()?0:ImpostorWorldToObjectDir(_MainLightPosition.xyz)*(_ShadowReceiverBias*_CaptureRadius);
 #if !defined(_IMPOSTOR_RECEIVE_SHADOWS_OFF)
 data.shadowCoord=TransformWorldToShadowCoord(TransformObjectToWorld(h.positionOS+shadowOffsetOS),false);
 #endif
 data.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(v.positionCS);
 SurfaceData surface=(SurfaceData)0;
 // Preserve diffuse energy and F0 for both source workflows using URP's BRDF.
 #if !defined(_IMPOSTOR_COLOR_ADJUSTMENTS) && !defined(_IMPOSTOR_REFLECTANCE_ADJUSTMENTS) && !defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
 surface.specular=h.reflectance.rgb;
 surface.albedo=h.albedo*_BaseColor.rgb*_BaseColorGain*h.reflectance.a/max(1-ReflectivitySpecular(surface.specular),HALF_MIN);
 surface.smoothness=saturate(h.smoothness*_SmoothnessScale);surface.occlusion=lerp(1,h.ao,_OcclusionStrength);
 surface.emission=h.emission;
 #else
 half3 albedo=h.albedo;
 #if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
 albedo=max(0,(albedo-.18h)*_AlbedoContrast+.18h+_AlbedoLift);
 half luminance=dot(albedo,half3(.2126h,.7152h,.0722h));
 albedo=max(0,lerp(luminance.xxx,albedo,_AlbedoSaturation));
 // One stable variation per instance, independent of camera and selected frame.
 albedo=lerp(albedo,albedo*_HueVariation.rgb,iv.hue*_HueVariation.a);
 #endif
 half3 capturedF0=h.reflectance.rgb;half diffuseWeight=h.reflectance.a;
 #if defined(_IMPOSTOR_MATERIAL_ADJUSTMENTS)
 half metallicDelta=(saturate(h.metallic*_MetallicInfluence)-h.metallic)*(1-saturate(h.specularWorkflow));
 capturedF0=saturate(capturedF0+(h.albedo-.04h)*metallicDelta);
 diffuseWeight=saturate(diffuseWeight-.96h*metallicDelta);
 #endif
 surface.specular=capturedF0;
 surface.smoothness=saturate(h.smoothness*_SmoothnessScale);
 surface.occlusion=saturate(lerp(1,h.ao,_OcclusionStrength));
 surface.emission=h.emission;
 #if defined(_IMPOSTOR_REFLECTANCE_ADJUSTMENTS)
 surface.specular=saturate(capturedF0*_SpecularTint.rgb*_SpecularStrength);
 // Artistic specular boosts must not drive a nonzero diffuse payload into a
 // zero-energy denominator when URP reconstructs the specular-workflow BRDF.
 if (diffuseWeight>0) surface.specular=min(surface.specular,.999h);
 surface.smoothness=saturate(h.smoothness*_SmoothnessScale+_SmoothnessOffset);
 // Zero reflectance is an explicit artist override. Remove the stock grazing
 // lobe as well by supplying zero smoothness, without replacing URP lighting.
 if (_SpecularStrength<=0 || !any(_SpecularTint.rgb>0)) surface.smoothness=0;
 half occlusion=saturate((h.ao-.5h)*_OcclusionContrast+.5h+_OcclusionOffset);
 surface.occlusion=saturate(lerp(1,occlusion,_OcclusionStrength));
 surface.emission=min(h.emission*_EmissionTint.rgb*_EmissionStrength,HALF_MAX);
 #endif
 surface.albedo=albedo*_BaseColor.rgb*_BaseColorGain*diffuseWeight/max(1-ReflectivitySpecular(surface.specular),HALF_MIN);
 #endif
 surface.alpha=1;surface.normalTS=float3(0,0,1);
 ImpostorBakedSunVisibility=1;
 #if defined(_IMPOSTOR_SELF_SHADOW_VOLUME)
 [branch]if(ImpostorSelfShadowWeight(ws,true)>0)
     ImpostorBakedSunVisibility=lerp(1,ImpostorSelfVisibility(h.positionOS,h.normalOS,iv.selfShadow),ImpostorMainLightShadowStrength()*_SelfShadowStrength);
 #endif
 #if defined(_IMPOSTOR_SUBSURFACE)
 // Raw captured albedo, independent of the surface grading and gain above.
 surface.emission+=ImpostorSubsurface(data,surface,h.albedo);
 #endif
 color=UniversalFragmentPBR(data,surface,true,UseSpecularHighlights(),false,false,true,false,UseEnvironmentReflections());
 color.a=1;
 #if defined(IMPOSTOR_COVERAGE_MASK)
 if(IsAlphaToMaskAvailable())coverageMask=ImpostorSampleMask(outputCoverage,v.positionCS.xy);
 #endif
 color.rgb=BlendDistanceFog(color.rgb,ImpostorFogPosition(cs));
 #endif
}
#endif
