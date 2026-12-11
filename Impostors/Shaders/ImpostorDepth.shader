Shader "Hidden/Impostors/Depth"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
            #pragma target 4.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        ENDHLSL

        Pass
        {
            Name "CopyOpaqueDepth"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCopy

            float FragCopy(Varyings input) : SV_Target
            {
                return LOAD_TEXTURE2D_X(_BlitTexture, uint2(input.positionCS.xy)).r;
            }
            ENDHLSL
        }
        Pass
        {
            // Opaque depth as float bits, the start of the depth pass's software early depth test (_IMPOSTOR_DEPTH_IMAGE).
            Name "CopyOpaqueDepthBits"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCopyBits

            uint FragCopyBits(Varyings input) : SV_Target
            {
                return asuint(LOAD_TEXTURE2D_X(_BlitTexture, uint2(input.positionCS.xy)).r);
            }
            ENDHLSL
        }
        Pass
        {
            // Brings impostor depth from the camera depth texture into the camera's own depth attachment, at every pixel a
            // steady impostor won. Under depth priming the attachment already holds it.
            Name "FillImpostorDepth"
            ZTest LEqual
            ZWrite On
            Cull Off
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragFill

            // The tree that won each pixel in the impostor depth pass (ImpostorOwnerKey in ImpostorCore.hlsl). The key's high
            // bit marks impostors crossfading with a mesh LOD, which URP's opaque pass already drew with their depth.
            Texture2D<uint> _ImpostorFillOwnerId;
            #define IMPOSTOR_OWNER_FADING 0x80000000u

            void FragFill(Varyings input, out float depth : SV_Depth)
            {
                uint2 pixel = uint2(input.positionCS.xy);
                uint owner = _ImpostorFillOwnerId.Load(int3(pixel, 0));
                if (owner == 0 || owner >= IMPOSTOR_OWNER_FADING)
                {
                    discard;
                }

                depth = LOAD_TEXTURE2D_X(_BlitTexture, pixel).r;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
