#pragma target 5.0
// HLSLcc drops SV_DepthLessEqual on Vulkan, which turns off early depth testing for every impostor fragment. DXC keeps it
// as the SPIR-V DepthLess execution mode, so the hardware still rejects hidden impostor fragments before shading.
#pragma use_dxc vulkan
#pragma multi_compile _ LOD_FADE_CROSSFADE
#pragma multi_compile _ _IMPOSTOR_INSTANCE_STATE
// Impostor tiers (ImpostorTier); camera passes only.
#pragma shader_feature_local _ _IMPOSTOR_TIER_MEDIUM _IMPOSTOR_TIER_LOW
#pragma vertex Vert
#pragma fragment Frag
#pragma multi_compile_instancing
#pragma shader_feature_local _IMPOSTOR_SELF_SHADOW_VOLUME
#pragma shader_feature_local _IMPOSTOR_MATERIAL_ADJUSTMENTS
#pragma shader_feature_local _IMPOSTOR_COLOR_ADJUSTMENTS
#pragma shader_feature_local_fragment _IMPOSTOR_REFLECTANCE_ADJUSTMENTS
#pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
#pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF
#pragma shader_feature_local_fragment _IMPOSTOR_SUBSURFACE
#pragma shader_feature_local_fragment _IMPOSTOR_RECEIVE_SHADOWS_OFF
#pragma multi_compile_fragment _ _IMPOSTOR_NO_ADDITIONAL_LIGHTS
#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
#pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
#pragma multi_compile _ _CLUSTER_LIGHT_LOOP
#pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
#pragma multi_compile_fragment _ _LIGHT_COOKIES
#pragma multi_compile _ _LIGHT_LAYERS
#pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
#pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
#pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
#pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
#pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
#include "ImpostorCore.hlsl"
