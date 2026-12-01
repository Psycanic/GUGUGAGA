Shader "GUGUGAGA/Pickup Outline"
{
    Properties
    {
        _OutlineColor ("Outline Color", Color) = (1, 0.76, 0.16, 1)
        _OutlineWidth ("Thickness (pixels)", Range(0, 12)) = 3
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZTest LEqual
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _OutlineColor;
                float _OutlineWidth;
                float4 _MeshCenter;
            CBUFFER_END
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings Vert(float3 positionOS : POSITION)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(positionOS);
                float4 center = TransformObjectToHClip(_MeshCenter.xyz);
                // Expand away from the projected mesh center, including vertices
                // on split-normal seams of hard-edged props such as the shelf book.
                float2 screen = GetScaledScreenParams().xy;
                float2 delta = (o.positionCS.xy * center.w - center.xy * o.positionCS.w) * screen;
                float2 outward = delta * rsqrt(max(dot(delta, delta), 1e-8));
                o.positionCS.xy += outward * (2 * _OutlineWidth / screen) * o.positionCS.w;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target { return _OutlineColor; }
            ENDHLSL
        }
    }
}
