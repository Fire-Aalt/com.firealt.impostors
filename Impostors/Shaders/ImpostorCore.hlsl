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
float4 _ProxyBoundsMin, _ProxyBoundsMax, _ProxyDiagonalMin, _ProxyDiagonalMax;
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
float _DetailFullPixels, _DetailReducedPixels;
float4 _SelfShadowInterior, _SelfShadowPadding;
float4 _SubsurfaceScatteringTint;
float _SubsurfaceScatteringStrength, _SubsurfaceScatteringRoughness, _SubsurfaceScatteringAmbient;
float _ShadowReceiverBias;
float _ImpostorLiveShadows;
float _ImpostorStateOffset;
float4 _StripPixels, _StripDistances;
float _StripElevation;
// 1 on materials that draw strip proxies (ImpostorWorldRenderer.RegisterStripLevels).
float _StripProxy;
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
#include "ImpostorProxyVolume.hlsl"
float3 DecodeNormal(float2 uv){float2 p=uv*2-1;float3 n=float3(p,1-abs(p.x)-abs(p.y));float t=saturate(-n.z);n.xy+=float2(n.x>=0?-t:t,n.y>=0?-t:t);return normalize(n);}
#if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_SHADOW) && !defined(IMPOSTOR_DEPTH_ONLY) && !defined(IMPOSTOR_NORMALS)
#define IMPOSTOR_FORWARD_SELF_SHADOW
#define IMPOSTOR_COVERAGE_MASK
#include "ImpostorSelfShadowProjection.hlsl"
#endif
// Picking and selection render into tiny targets, where a size-based detail level would be meaningless.
#if !defined(IMPOSTOR_SHADOW) && !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(SCENEPICKINGPASS) && !defined(SCENESELECTIONPASS)
#define IMPOSTOR_CAMERA_DETAIL
#endif
// Camera passes and the main light's shadow caster read per-instance view state that ImpostorInstanceState.compute
// wrote once per instance, instead of rebuilding it at every proxy vertex and interpolating ten attribute slots. The
// renderer feature enables the keyword around the views it computed. Every other view (cameras without the feature,
// punctual light shadows, picking, selection, bake captures) keeps the per-vertex path, and so do full hulls
// (_IMPOSTOR_VERTEX_VIEW): they cover many pixels each, where a per-pixel state read costs more than it saves.
#if defined(_IMPOSTOR_INSTANCE_STATE) && !defined(_IMPOSTOR_VERTEX_VIEW) && defined(DOTS_INSTANCING_ON) && !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(SCENEPICKINGPASS) && !defined(SCENESELECTIONPASS) && !(defined(IMPOSTOR_SHADOW) && defined(_CASTING_PUNCTUAL_LIGHT_SHADOW))
#define IMPOSTOR_USE_STATE
#endif
struct Attributes{float3 positionOS:POSITION;UNITY_VERTEX_INPUT_INSTANCE_ID};
// Use pixel-center rays in every pass. Centroid interpolation moves the ray
// between MSAA samples on internal proxy edges, changing distant coverage when
// the same volume is rasterized using different triangles.
// Conservative depth requires centroid SV_Position on D3D. The independent
// object-space varying remains at pixel center for projection and texture reads.
struct Varyings{linear noperspective centroid float4 positionCS:SV_POSITION;float3 positionOS:TEXCOORD0;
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
#if !defined(IMPOSTOR_OFFSCREEN_SHADE)
#define IMPOSTOR_PRIMED_FORWARD
// Set while URP primes depth: its opaque pass then tests Equal against the prepass and writes no depth.
float _ImpostorDepthPrimed;
#endif
#endif
#if defined(IMPOSTOR_OFFSCREEN_SHADE)
// _ScaledScreenParams describes the smaller buffer during this pass.
float _ImpostorNativeScreenHeight;
#define IMPOSTOR_DETAIL_SCREEN_HEIGHT _ImpostorNativeScreenHeight
#else
#define IMPOSTOR_DETAIL_SCREEN_HEIGHT _ScaledScreenParams.y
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
float ImpostorFarthestDepth(float4 depths)
{
 #if UNITY_REVERSED_Z
 return min(min(depths.x,depths.y),min(depths.z,depths.w));
 #else
 return max(max(depths.x,depths.y),max(depths.z,depths.w));
 #endif
}
#endif
#if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
float ImpostorSceneDepth(float4 positionCS)
{
 #if defined(IMPOSTOR_OFFSCREEN_SHADE)
 // At half scale a buffer pixel centre lands on the corner shared by the 2x2 native texels it covers.
 return ImpostorFarthestDepth(GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,
  UnityStereoTransformScreenSpaceTex(positionCS.xy/_ScaledScreenParams.xy)));
 #else
 return LOAD_TEXTURE2D_X(_CameraDepthTexture,uint2(positionCS.xy)).r;
 #endif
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
TEXTURE2D_X_FLOAT(_ImpostorOpaqueDepth);
#endif
// A per-tree key, hashed from the instance's world position. The feature's depth pass writes it next to the depth of
// the visible surface (a visibility buffer, Burns and Hunt 2013), so the offscreen shade can skip a tree's pixels where
// another surface won without reconstructing it first. The proxy's rasterized depth cannot do that: it lies in front of
// the surface, so in dense forests most hidden fragments still pass the depth test and were fully reconstructed.
// The top bit of a stored key marks a winner drawn large enough that its proxy covers every sample near the texel. The
// proxy of a tree a few pixels across covers only some of a buffer pixel's samples, and trees behind fill the others.
// At 6 pixels of bounding diameter the close and high Valley views matched shading without keys.
#define IMPOSTOR_VISIBILITY_LARGE 0x80000000u
#define IMPOSTOR_VISIBILITY_LARGE_PIXELS 6
// The tree's projected diameter in pixels of the current target.
float ImpostorProjectedDiameter(){
 float4x4 m=GetObjectToWorldMatrix();
 float radius=_CaptureRadius*length(float3(m[0][0],m[1][0],m[2][0]));
 if(unity_OrthoParams.w>.5)return radius*_ScaledScreenParams.y/max(unity_OrthoParams.y,1e-6);
 float3 center=mul(m,float4(_CaptureCenter.xyz,1)).xyz;
 return radius*abs(UNITY_MATRIX_P[1][1])*_ScaledScreenParams.y/max(distance(center,_WorldSpaceCameraPos),1e-3);
}
uint ImpostorVisibilityKey(){
 float4x4 m=GetObjectToWorldMatrix();
 uint key=asuint(m[0][3])*747796405u^asuint(m[1][3])*2891336453u^asuint(m[2][3])*3266489917u;
 key^=key>>16;key*=2246822519u;key^=key>>13;
 // Zero is the cleared value, which no tree owns.
 return (key|1u)&~IMPOSTOR_VISIBILITY_LARGE;
}
#if defined(IMPOSTOR_PREPASS_TEST) && defined(_IMPOSTOR_VISIBILITY_KEY)
#define IMPOSTOR_VISIBILITY_OUTPUT ,out uint visibility:SV_Target1
#else
#define IMPOSTOR_VISIBILITY_OUTPUT
#endif
#if defined(IMPOSTOR_OFFSCREEN_SHADE)
Texture2D<uint> _ImpostorVisibility;
// Set while _ImpostorVisibility holds this frame's keys at native resolution.
float _ImpostorVisibilityTest;
// xy: native pixels per buffer pixel; zw: the largest native texel coordinate.
float4 _ImpostorVisibilityParams;
#define IMPOSTOR_VISIBILITY_EXACT 0
#define IMPOSTOR_VISIBILITY_OWNER 1
#define IMPOSTOR_VISIBILITY_HIDDEN 2
// Classifies a buffer pixel by the native keys under it. A buffer pixel covers at most two native texels per axis while
// Render Scale is at least 0.5, so the 2x2 texels around its centre see every key its samples can land on.
//   EXACT:  a texel shows no impostor (sky, ground, a mesh) or a small one. Its samples may belong to any tree behind,
//           so the tree keeps the exact depth test after reconstruction. Tiny trees fill each other's gaps there.
//   OWNER:  every texel shows a large impostor and this tree won one of them. The pixel lies inside closed canopy.
//   HIDDEN: every texel shows another large impostor. The tree is skipped before reconstruction.
uint ImpostorVisibilityState(float4 positionCS){
 float2 native=positionCS.xy*_ImpostorVisibilityParams.xy-.5;
 int2 base=(int2)floor(native),limit=(int2)_ImpostorVisibilityParams.zw;
 int2 low=clamp(base,0,limit),high=clamp(base+1,0,limit);
 uint4 keys=uint4(_ImpostorVisibility.Load(int3(low,0)),_ImpostorVisibility.Load(int3(high.x,low.y,0)),
  _ImpostorVisibility.Load(int3(low.x,high.y,0)),_ImpostorVisibility.Load(int3(high,0)));
 if(any((keys&IMPOSTOR_VISIBILITY_LARGE)==0))return IMPOSTOR_VISIBILITY_EXACT;
 return any((keys&~IMPOSTOR_VISIBILITY_LARGE)==ImpostorVisibilityKey())?IMPOSTOR_VISIBILITY_OWNER:IMPOSTOR_VISIBILITY_HIDDEN;
}
// Whole quads only, like ImpostorQuadHidden, which keeps the derivatives of surviving lanes valid.
bool ImpostorQuadHiddenByOthers(uint state){
 float hidden=state==IMPOSTOR_VISIBILITY_HIDDEN?1:0;
 return hidden>.5&&ddx_fine(hidden)==0&&ddy_fine(hidden)==0&&ddx_fine(ddy_fine(hidden))==0;
}
#endif

// 1 keeps full parallax and frame blending, 0 is the cheapest representation.
// Driven by the tree's projected diameter at the camera's resolution, so the
// feature's Render Scale does not change the view at the end of a LOD fade.
float ImpostorDetail(float3 cameraOS)
{
 float projected=_CaptureRadius*abs(UNITY_MATRIX_P[1][1])*IMPOSTOR_DETAIL_SCREEN_HEIGHT;
 float pixels=unity_OrthoParams.w>.5?projected*length(GetObjectToWorldMatrix()[0].xyz):projected/max(length(cameraOS-_CaptureCenter.xyz),.001);
 return ImpostorDetailFromPixels(pixels,_DetailFullPixels,_DetailReducedPixels);
}

float4 LoadViewRectangle(float frame)
{
 float4 rectangle=float4(1-2*_Border,1-2*_Border,_Border,_Border);
 if(_HasFrameRectangles>.5)rectangle=LOAD_TEXTURE2D(_FrameRectangles,uint2((uint)frame,0));
 return rectangle;
}

// Per-instance view state, from the varyings or from the instance state buffer.
struct ImpostorInstanceView{float3 originOS,directionOS,frames,weights;float4 rect0,rect1,rect2;float detail,hue;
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
// The viewer an instance's state describes, for the quad proxy's orientation.
void LoadInstanceViewer(out float3 originOS,out float3 directionOS){
 uint4 s0=IMPOSTOR_STATE_BUFFER[ImpostorStateIndex()];
 bool parallel=(s0.w&IMPOSTOR_STATE_PARALLEL)!=0;
 originOS=parallel?0:asfloat(s0.xyz);directionOS=parallel?asfloat(s0.xyz):0;
}
ImpostorInstanceView LoadInstanceView(){
 uint index=ImpostorStateIndex();
 uint4 s0=IMPOSTOR_STATE_BUFFER[index],s1=IMPOSTOR_STATE_BUFFER[index+1];
 bool parallel=(s0.w&IMPOSTOR_STATE_PARALLEL)!=0;
 ImpostorInstanceView iv=(ImpostorInstanceView)0;
 iv.originOS=parallel?0:asfloat(s0.xyz);iv.directionOS=parallel?asfloat(s0.xyz):0;
 iv.frames=ImpostorUnpackFrames(s0.w,_Frames);iv.detail=asfloat(s1.z);
 iv.weights=ImpostorCellWeights(asfloat(s1.xy),ImpostorCellUpper(s0.w));
 #ifdef IMPOSTOR_CAMERA_DETAIL
 iv.weights=FocusViewFrames(iv.weights,iv.detail);
 #endif
 iv.rect0=LoadViewRectangle(iv.frames.x);iv.rect1=LoadViewRectangle(iv.frames.y);iv.rect2=LoadViewRectangle(iv.frames.z);
 #if defined(_IMPOSTOR_COLOR_ADJUSTMENTS)
 iv.hue=ImpostorHueSeed(TransformObjectToWorld(float3(0,0,0)));
 #endif
 #ifdef IMPOSTOR_FORWARD_SELF_SHADOW
 iv.selfShadow.frames=ImpostorUnpackFrames(s0.w>>15,_Frames);
 iv.selfShadow.weights=(s0.w&IMPOSTOR_STATE_SUN)!=0?ImpostorCellWeights(ImpostorUnpackHalves(s1.w),ImpostorCellUpper(s0.w>>15)):0;
 #endif
 return iv;
}
#endif
ImpostorInstanceView ImpostorGetView(Varyings v){
 #if defined(IMPOSTOR_USE_STATE)
 return LoadInstanceView();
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

// Quad proxy corners carry this object-space z (ImpostorProxy.BILLBOARD_MARKER) and their corner in x and y.
#define IMPOSTOR_BILLBOARD_MARKER 65536.0
// Places a quad proxy corner on the rectangle that faces the viewer and covers the baked volume's bounding box. The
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
// Camera rows baked at the cutoff, for passes that clip there (ImpostorStripLayout.CLIP_OFFSET).
#if !defined(IMPOSTOR_COVERAGE_MASK) && !defined(IMPOSTOR_SHADOW)
#define IMPOSTOR_STRIP_PASS_OFFSET 34u
#else
#define IMPOSTOR_STRIP_PASS_OFFSET 0u
#endif
// Validation: strips draw their bounding quad instead (ImpostorWorldRenderer.StripFallback).
float _ImpostorStripFallback;
// |P[1][1]| * camera target height, shared by every camera pass of a frame (ImpostorWorldRenderer.DispatchInstanceState).
float _ImpostorProjectionScale;
uint ImpostorStripLevel(uint texel){return texel<16u?0u:texel<24u?1u:texel<28u?2u:3u;}
uint ImpostorStripOffset(uint level){return level==0u?0u:level==1u?16u:level==2u?24u:28u;}
uint ImpostorStripRowCount(uint level){return level==0u?16u:level==1u?8u:level==2u?4u:1u;}
// Places a strip proxy corner on its row of the camera-facing card, on the near support plane of ImpostorBillboard. The
// row's edges were baked (ImpostorStripBaker) to enclose everything the impostor can draw from the instance's blend triangle, for the camera distances and screen sizes its level is drawn at. The vertex
// shader checks those bounds: a level drawn at coarser mips than it was baked for reads a coarser level's rows, and
// views nearer than baked, from far below the horizon or from punctual lights draw the bounding quad on the first row.
// Returns false for rows that are empty or unused here; all four corners of such a row agree, so its triangles collapse.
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
 uint row=texel-ImpostorStripOffset(level);
 [unroll]for(uint i=0;i<3u;i++){
  if(level<3u&&pixels<_StripPixels[level]){level++;texel=row<ImpostorStripRowCount(level)?ImpostorStripOffset(level)+row:IMPOSTOR_STRIP_NONE;}
 }
 #endif
 [branch]if(fallback){positionOS=ImpostorBillboard(marker.xy*2-1,originOS,directionOS);return firstRow;}
 if(texel==IMPOSTOR_STRIP_NONE)return false;
 uint frames=(uint)_Frames,cells=frames-1u,cell=packedCell&16383u,cellX=cell%frames,cellY=cell/frames;
 bool upperHalf=(packedCell&16384u)!=0u;
 uint blendTriangle=(cellY*cells+cellX)*2u+(upperHalf?1u:0u);
 if(toward.y<0)blendTriangle+=cells*cells*2u;
 float4 bounds=LOAD_TEXTURE2D(_StripRows,uint2(texel+IMPOSTOR_STRIP_PASS_OFFSET,blendTriangle));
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
 positionOS=center+toward*support+(right*corner.x+up*corner.y)*_CaptureRadius;
 return true;
}
#if !defined(IMPOSTOR_SHADOW) && !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(SCENEPICKINGPASS) && !defined(SCENESELECTIONPASS)
#define IMPOSTOR_THINNING
// x: distance at which far trees start thinning out, 0 when off. y: the start moves out to at least y times the camera's
// height above the tree. Set by the renderer feature around camera passes.
float4 _ImpostorThinning;
// Stochastic simplification of aggregate detail (Cook, Halstead, Planck and Ryu 2007): beyond the distance, a stable
// random subset of trees is left out, keeping a share of distance/d at distance d. Far forests are layered so deeply
// that every pixel ray crosses the empty corners of dozens of tiny proxies, and each such fragment pays for a full
// reconstruction before its alpha test fails. Thinning the layers removes most of that work while the canopy stays
// closed. That holds only where rays graze the canopy: the number of trees a ray crosses grows with 1/sin(elevation)
// = d/h, so the start scales with the camera height h and views from above, a few trees deep, keep every tree.
// Shadow casters are never thinned.
bool ImpostorThinnedOut(){
 [branch]if(_ImpostorThinning.x<=0)return false;
 float4x4 m=GetObjectToWorldMatrix();float3 origin=float3(m[0][3],m[1][3],m[2][3]);
 float start=max(_ImpostorThinning.x,_ImpostorThinning.y*abs(_WorldSpaceCameraPos.y-origin.y));
 float keep=start/max(distance(origin,_WorldSpaceCameraPos),1e-3);
 uint hash=asuint(origin.x)*2654435761u^asuint(origin.z)*2246822519u^asuint(origin.y)*3266489917u;
 hash^=hash>>15;hash*=2246822519u;hash^=hash>>13;
 return (hash&0xffffu)*(1.0/65536)>=keep;
}
#endif
Varyings Vert(Attributes v){
 Varyings o=(Varyings)0;UNITY_SETUP_INSTANCE_ID(v);UNITY_TRANSFER_INSTANCE_ID(v,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
 #if defined(IMPOSTOR_THINNING)
 // Every vertex of a thinned tree lands on one point, so its triangles are culled before rasterization.
 [branch]if(ImpostorThinnedOut())return o;
 #endif
 #if defined(DOTS_INSTANCING_ON)
 o.dotsInstance=GetDOTSInstanceIndex()|((uint)GetDOTSInstanceCrossfadeSnorm8()<<24);
 #endif
 // The proxy is a convex hull drawn as is: its front faces bound the surface from every direction.
 o.positionOS=v.positionOS;o.positionCS=TransformObjectToHClip(v.positionOS);
 #if defined(IMPOSTOR_USE_STATE)
 [branch]if(v.positionOS.z>IMPOSTOR_BILLBOARD_MARKER*.5){
  float3 originOS,directionOS;LoadInstanceViewer(originOS,directionOS);
  [branch]if(v.positionOS.z>IMPOSTOR_STRIP_MARKER*.75){
   float3 corner;
   if(!ImpostorStripCorner(v.positionOS,originOS,directionOS,IMPOSTOR_STATE_BUFFER[ImpostorStateIndex()].w&32767u,corner)){o.positionCS=0;return o;}
   o.positionOS=corner;
  }else o.positionOS=ImpostorBillboard(v.positionOS.xy,originOS,directionOS);
  o.positionCS=TransformObjectToHClip(o.positionOS);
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
 [branch]if(v.positionOS.z>IMPOSTOR_STRIP_MARKER*.75){
  float stripCell,stripUpper;float2 stripFraction;ImpostorSelectCell(direction,_Frames,stripCell,stripUpper,stripFraction);
  float3 corner;
  if(!ImpostorStripCorner(v.positionOS,o.originOS,o.directionOS,ImpostorPackCell(stripCell,stripUpper),corner)){Varyings collapsed=(Varyings)0;return collapsed;}
  o.positionOS=corner;o.positionCS=TransformObjectToHClip(o.positionOS);
 }else if(v.positionOS.z>IMPOSTOR_BILLBOARD_MARKER*.5){o.positionOS=ImpostorBillboard(v.positionOS.xy,o.originOS,o.directionOS);o.positionCS=TransformObjectToHClip(o.positionOS);}
 #ifdef IMPOSTOR_SHADOW
 o.positionCS=ApplyShadowClamping(o.positionCS);
 #endif
 #ifdef IMPOSTOR_DEBUG_CAPTURE
 o.positionCS=mul(_BakeViewProjection,float4(TransformObjectToWorld(o.positionOS),1));
 #endif
 // DXC (Vulkan) crashes when an out argument is a member of the struct this function returns, so select into locals.
 float3 frames,weights;SelectViewFrames(direction,frames,weights);o.frames=frames;o.weights=weights;
 o.detail=1;
 #ifdef IMPOSTOR_CAMERA_DETAIL
 o.detail=ImpostorDetail(cameraOS);
 o.weights=FocusViewFrames(o.weights,o.detail);
 #endif
 o.rect0=LoadViewRectangle(o.frames.x);o.rect1=LoadViewRectangle(o.frames.y);o.rect2=LoadViewRectangle(o.frames.z);
 #ifdef IMPOSTOR_FORWARD_SELF_SHADOW
 o.selfShadow=BuildSelfShadowVaryings();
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
struct ImpostorView{float frame,weight;float2 uv,uvDx,uvDy,corrected;float3 right,up;float4 rect;float denominator,time;half4 color;float hitTime,valid,coverageScale;};
// The baker keeps each mip's alpha-test coverage, but a frame only a few texels across cannot hold a partial silhouette:
// at a 0.5 cutoff its 2x2 and 1x1 levels round a 40% tree down to nothing, so forests of one or two pixel trees lost
// close to half their canopy and turned see-through. Coverage reads stop at the mip where a frame still spans this
// many texels. A smaller tree then point-samples its silhouette instead of averaging it away, which keeps the forest's
// coverage right on average. Shading attributes keep the full mip chain.
#define IMPOSTOR_COVERAGE_TEXELS 16
float ImpostorCoverageGradientScale(float2 uvDx,float2 uvDy){
 uint width,height,elements;_BaseArray.GetDimensions(width,height,elements);
 float footprint=max(length(uvDx),length(uvDy))*width;
 return min(1,width/(IMPOSTOR_COVERAGE_TEXELS*max(footprint,1e-6)));
}
ImpostorView PrepareView(float frame,float weight,float4 rect,float3 origin,float3 ray){
 ImpostorView view=(ImpostorView)0;view.frame=frame;view.weight=weight;view.rect=rect;
 float3 d=HemiDecode(float2(fmod(frame,_Frames),floor(frame/_Frames))/(_Frames-1));FrameBasis(d,view.right,view.up);
 float denominator=dot(ray,d);view.denominator=abs(denominator)<.0001?-.0001:denominator;
 view.time=dot(_CaptureCenter.xyz-origin,d)/view.denominator;
 float3 p=origin+ray*view.time-_CaptureCenter.xyz;
 view.uv=(float2(dot(p,view.right),dot(p,view.up))/(_CaptureRadius*2)+.5)*rect.xy+rect.zw;
 view.uvDx=ddx(view.uv);view.uvDy=ddy(view.uv);
 view.coverageScale=ImpostorCoverageGradientScale(view.uvDx,view.uvDy);
 return view;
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
 [branch]if(view.weight<=0)return;
 // Depth and colour share the coverage mip limit, so a silhouette and its depth come from the same level.
 float2 coverageDx=view.uvDx*view.coverageScale,coverageDy=view.uvDy*view.coverageScale;
 float depth=SAMPLE_TEXTURE2D_ARRAY_GRAD(_DepthArray,sampler_PointClamp,view.uv,view.frame,coverageDx*.5,coverageDy*.5).r;
 // At zero detail the first depth read doubles as the surface depth and parallax is skipped.
 float2 uv=view.uv;float surfaceDepth=depth;
 [branch]if(detail>0){
  float t=view.time+((depth*2-1)*_CaptureRadius)/view.denominator;
  float3 p=origin+ray*t-_CaptureCenter.xyz;
  float2 corrected=(float2(dot(p,view.right),dot(p,view.up))/(_CaptureRadius*2)+.5)*view.rect.xy+view.rect.zw;
  uv=lerp(uv,corrected,detail);
  // Depth at the corrected colour sample reconstructs that surface, rather than
  // the unrelated texel used to calculate the single UV correction.
  surfaceDepth=SAMPLE_TEXTURE2D_ARRAY_GRAD(_DepthArray,sampler_PointClamp,uv,view.frame,coverageDx*.5,coverageDy*.5).r;
 }
 view.color=SAMPLE_TEXTURE2D_ARRAY_GRAD(_BaseArray,sampler_BaseArray,uv,view.frame,coverageDx,coverageDy);
 view.valid=all(uv>=_Border)&&all(uv<=1-_Border)&&depth>0.00002&&surfaceDepth>0.00002?1:0;
 view.hitTime=view.time+((surfaceDepth*2-1)*_CaptureRadius)/view.denominator;
 view.corrected=uv;
 float score=view.weight*view.color.a*view.valid;
 h.coverage+=score;
 if(score>.05)nearestHit=min(nearestHit,view.hitTime);
}
void AccumulateView(ImpostorView view,float surfaceFocus,float nearestHit,float tolerance,inout Hit h,inout float weight,inout float distance,inout float surfaceWeight){
 [branch]if(view.weight<=0)return;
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
// The view ray through a proxy point and its interval inside the baked volume.
float2 ImpostorViewRay(float3 positionOS,ImpostorInstanceView iv,out float3 origin,out float3 ray){
 origin=iv.originOS;ray=normalize(positionOS-origin);
 if(dot(iv.directionOS,iv.directionOS)>.5){ray=iv.directionOS;origin=positionOS-ray*(_CaptureRadius*4);}
 // A strip lies on the bounding box's near support plane, in front of the whole volume, and its rows were baked to
 // drop every ray that misses it (BakeStrips.compute). Its fragments start on the strip and skip the 14-plane test.
 [branch]if(_StripProxy>.5)return float2(dot(positionOS-origin,ray),1e20);
 return IntersectProxyVolume(origin,ray);
}
Hit Reconstruct(float3 positionOS,float3 centroidOS,ImpostorInstanceView iv){
 float3 origin,ray;
 float2 proxyInterval=ImpostorViewRay(positionOS,iv,origin,ray);
 #if defined(IMPOSTOR_COVERAGE_MASK)
 // On an MSAA target a proxy only one or two pixels wide covers some samples of pixels whose centre lies outside it.
 // Their centre ray misses the volume, so those samples were dropped, while pixels with their centre inside keep only
 // their covered samples: tiny trees lost a large share of their coverage, more with every doubling of MSAA. Such a
 // pixel aims its ray at the centroid of its covered samples instead.
 [branch]if(IsAlphaToMaskAvailable()&&proxyInterval.y<=max(proxyInterval.x,0)){
  positionOS=centroidOS;proxyInterval=ImpostorViewRay(positionOS,iv,origin,ray);
 }
 #endif
 positionOS=origin+ray*max(proxyInterval.x,0);
 Hit h=(Hit)0;float weight=0;float distance=0;float nearestHit=1e20;
 ImpostorView view0=PrepareView(iv.frames.x,iv.weights.x,iv.rect0,origin,ray);
 ImpostorView view1=PrepareView(iv.frames.y,iv.weights.y,iv.rect1,origin,ray);
 ImpostorView view2=PrepareView(iv.frames.z,iv.weights.z,iv.rect2,origin,ray);
 SampleView(view0,origin,ray,iv.detail,h,nearestHit);
 SampleView(view1,origin,ray,iv.detail,h,nearestHit);
 SampleView(view2,origin,ray,iv.detail,h,nearestHit);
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
 #else
 clip(h.coverage-_Cutoff);h.outputCoverage=1;
 #endif
 // Keep helper lanes alive through UV and coverage derivatives. Discarding
 // proxy misses earlier makes alpha-to-coverage unstable at small tree edges.
 clip(proxyInterval.y-max(proxyInterval.x,0));
 // Normal, AO and reflectance change slowly between neighbouring views, so read them only from
 // frames near the strongest one. Weights reach zero continuously, so a frame leaves without a pop.
 float3 frameScores=float3(view0.weight*view0.color.a*view0.valid,view1.weight*view1.color.a*view1.valid,view2.weight*view2.color.a*view2.valid);
 float3 surfaceFocus=max(frameScores-max(frameScores.x,max(frameScores.y,frameScores.z))*IMPOSTOR_FRAME_FOCUS,0);
 float surfaceWeight=0;
 AccumulateView(view0,surfaceFocus.x,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 AccumulateView(view1,surfaceFocus.y,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 AccumulateView(view2,surfaceFocus.z,nearestHit,tolerance,h,weight,distance,surfaceWeight);
 float inv=rcp(max(weight,.00001));h.albedo*=inv;
 #if !defined(IMPOSTOR_DEBUG_CAPTURE) && !defined(IMPOSTOR_DEPTH_ONLY)
 float surfaceInv=rcp(max(surfaceWeight,.00001));
 h.normalOS=normalize(h.normalOS+float3(0,0,.000001));h.ao*=surfaceInv;h.smoothness*=surfaceInv;h.reflectance*=surfaceInv;h.emission*=inv;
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
void Frag(Varyings v,out float4 color:SV_Target,out float depth:IMPOSTOR_DEPTH IMPOSTOR_COVERAGE_OUTPUT IMPOSTOR_VISIBILITY_OUTPUT){
 #if defined(IMPOSTOR_COVERAGE_MASK)
 coverageMask=~0u;
 #endif
 ImpostorSetupFragmentInstance(v);UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
 #if defined(IMPOSTOR_PREPASS_TEST) && defined(_IMPOSTOR_VISIBILITY_KEY)
 visibility=ImpostorVisibilityKey()|(ImpostorProjectedDiameter()>=IMPOSTOR_VISIBILITY_LARGE_PIXELS?IMPOSTOR_VISIBILITY_LARGE:0);
 #endif
 #if defined(IMPOSTOR_URP_PREPASS)
 [branch]if(_ImpostorOwnsPrepass>.5){color=0;depth=v.positionCS.z;discard;return;}
 #endif
 #if defined(IMPOSTOR_FORWARD_SELF_SHADOW)
 float sceneDepth=0;
 #if defined(IMPOSTOR_PRIMED_FORWARD)
 bool primed=_ImpostorDepthPrimed>.5;
 #else
 bool primed=false;
 #endif
 #if defined(IMPOSTOR_OFFSCREEN_SHADE)
 uint visibilityState=IMPOSTOR_VISIBILITY_EXACT;
 [branch]if(_ImpostorVisibilityTest>.5){
  visibilityState=ImpostorVisibilityState(v.positionCS);
  if(ImpostorQuadHiddenByOthers(visibilityState)){color=0;depth=v.positionCS.z;discard;return;}
 }
 #endif
 [branch]if(_ImpostorSceneDepthTest>.5||primed){
  sceneDepth=ImpostorSceneDepth(v.positionCS);
  if(ImpostorQuadHidden(sceneDepth,v.positionCS)){color=0;depth=v.positionCS.z;discard;return;}
 }
 #endif
 #if defined(IMPOSTOR_PREPASS_TEST)
 [branch]if(ImpostorQuadHidden(LOAD_TEXTURE2D_X(_ImpostorOpaqueDepth,uint2(v.positionCS.xy)).r,v.positionCS)){color=0;depth=v.positionCS.z;discard;return;}
 #endif
 ImpostorInstanceView iv=ImpostorGetView(v);
 // Evaluated outside the branches that use it, in uniform control flow.
 #if defined(SHADER_API_METAL) || defined(SHADER_API_GLES3) || defined(SHADER_API_WEBGPU)
 float3 centroidOS=v.positionOS;
 #else
 float3 centroidOS=EvaluateAttributeCentroid(v.positionOS);
 #endif
 Hit h=Reconstruct(v.positionOS,centroidOS,iv);
 #if defined(LOD_FADE_CROSSFADE)
 LODFadeCrossFade(v.positionCS);
 #endif
 half outputCoverage=h.outputCoverage;
 #if defined(IMPOSTOR_OFFSCREEN_SHADE)
 // Inside closed canopy the trees skipped as hidden would have filled the samples a partly covering winner leaves, so
 // the winners take every sample instead. Otherwise the background showed through dense forests as a fine pattern.
 if(visibilityState==IMPOSTOR_VISIBILITY_OWNER)outputCoverage=1;
 #endif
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
 #if defined(IMPOSTOR_DEBUG_CAPTURE)
 color=float4(h.albedo,h.coverage);
 return;
 #elif defined(SCENEPICKINGPASS)
 color=unity_SelectionID;return;
 #elif defined(SCENESELECTIONPASS)
 color=float4(_ObjectId,_PassValue,1,1);return;
 #elif defined(IMPOSTOR_DEPTH_ONLY)
 color=float4(0,0,0,outputCoverage);return;
 #elif defined(IMPOSTOR_NORMALS)
 #if defined(_GBUFFER_NORMALS_OCT)
 float2 octNormal=PackNormalOctQuadEncode(normal);color=half4(PackFloat2To888(saturate(octNormal*.5+.5)),outputCoverage);
 #else
 color=half4(normal,outputCoverage);
 #endif
 return;
 #elif defined(IMPOSTOR_SHADOW)
 color=float4(0,0,0,outputCoverage);return;
 #else

 #if defined(IMPOSTOR_PRIMED_FORWARD)
 [branch]if(primed){
  if(!ImpostorMatchesScene(depth,sceneDepth)){color=0;discard;return;}
  depth=sceneDepth;
 }
 else
 #endif
 [branch]if(_ImpostorSceneDepthTest>.5&&ImpostorBehindScene(depth,sceneDepth)){color=0;discard;return;}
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
 data.shadowCoord=TransformWorldToShadowCoord(TransformObjectToWorld(h.positionOS+shadowOffsetOS),false);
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
