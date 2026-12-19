// URDF 3D "ghost" overlay drawn on top of the raw (NOT undistorted) camera video.
//
// The vertex shader does NOT use Unity's camera / projection matrices. unity_ObjectToWorld carries
// camera_from_mesh = (calibrated optical frame)^-1 * FK(link) * <visual origin, scale>, i.e. vertices land
// directly in the OpenCV right-handed optical frame (+X right, +Y down, +Z forward). The shader then
// applies the exact OpenCV lens model of the view (plumb_bob / rational_polynomial with prism + tilt,
// or fisheye equidistant), image_rotation = 180 and the SBS uv_rect mapping, and emits clip-space
// positions for an off-screen RenderTexture that covers the whole video texture.
//
// Guards (per vertex, triangle discarded when any vertex fails): z >= near (4 cm), undistorted
// |x/z|,|y/z| <= 1.25x image half-extent, r <= monotonic distortion radius, radial factor > 0.2 and
// d(r_d)/dr > 0 (Brown-Conrady fold-back), fisheye theta <= max monotonic theta. Fragments outside the
// view's own image rectangle are discarded so SBS eyes never bleed into each other.
//
// Pass 0: depth-only Z-prepass (ColorMask 0, ZWrite On, ZTest LEqual).
// Pass 1: translucent shell (ZWrite Off, ZTest Equal) -> only the nearest surface of every pixel is
//         shaded once (no stacked inner triangles): saturated near-constant fill (no grey / white wash-out)
//         + sharp, near-opaque Fresnel outline (high-power Fresnel + narrow silhouette band) so the contour
//         stays crisp over white floors, silver arm links and black grippers alike.
// Output is straight (non-premultiplied) RGBA so a default UI RawImage composites it over the video.
Shader "XRoboToolkit/UrdfGhostMesh"
{
    Properties
    {
        _GhostColor ("Shell Color (rgb) / Alpha (a)", Color) = (1.0, 0.271, 0.0, 0.38)
        _RimColor ("Rim Color (rgb) / Alpha (a)", Color) = (1.0, 0.478, 0.0, 0.95)
        _RimShape ("Rim: band start, band end, fresnel power, fresnel gain", Vector) = (0.58, 0.74, 3.0, 0.55)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" "PreviewType" = "Plane" }
        Cull Off

        CGINCLUDE
        #include "UnityCG.cginc"

        // Raw device depth of the far plane (UNITY_NEAR_CLIP_VALUE comes from HLSLSupport.cginc):
        // reversed-Z (Metal/Vulkan/D3D) near = 1, far = 0; OpenGL ES near = -1, far = 1.
        #if defined(UNITY_REVERSED_Z)
            #define URDF_FAR_CLIP_VALUE 0.0
        #else
            #define URDF_FAR_CLIP_VALUE 1.0
        #endif

        // Per-view globals (CommandBuffer.SetGlobalVector); intentionally not in the Properties block.
        float4 _UrdfIntrinsics; // fx, fy, cx, cy
        float4 _UrdfImage;      // width, height, rotate180 (0/1), model (0 pinhole, 1 equidistant)
        float4 _UrdfRadialA;    // k1, k2, k3, k4
        float4 _UrdfRadialB;    // k5, k6, p1, p2
        float4 _UrdfPrism;      // s1, s2, s3, s4
        float4 _UrdfFisheye;    // e1, e2, e3, e4
        float4 _UrdfGuard;      // guard |x/z|, guard |y/z|, max r^2 (pinhole), max theta (fisheye)
        float4 _UrdfDepth;      // near, far, flipY (+1/-1), hasTilt (0/1)
        float4 _UrdfTilt0;
        float4 _UrdfTilt1;
        float4 _UrdfTilt2;
        float4 _UrdfUvRect;     // rx, ry, rw, rh (Unity bottom-left origin)

        fixed4 _GhostColor;
        fixed4 _RimColor;
        float4 _RimShape;

        struct appdata
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
        };

        struct v2f
        {
            float4 pos : SV_POSITION;
            float3 normalCam : TEXCOORD0;
            float3 toCam : TEXCOORD1;
            float3 info : TEXCOORD2; // view-normalized u, v (top-left origin), validity
        };

        // OpenCV camera point -> stream pixel (after image_rotation). Returns false outside the guards.
        bool UrdfProject(float3 pc, out float2 pix)
        {
            pix = float2(0, 0);
            if (pc.z < _UrdfDepth.x)
            {
                return false;
            }
            float x = pc.x / pc.z;
            float y = pc.y / pc.z;
            if (abs(x) > _UrdfGuard.x || abs(y) > _UrdfGuard.y)
            {
                return false;
            }
            float r2 = x * x + y * y;
            float xd;
            float yd;
            if (_UrdfImage.w > 0.5)
            {
                float r = sqrt(r2);
                float theta = atan(r);
                if (theta > _UrdfGuard.w)
                {
                    return false;
                }
                float t2 = theta * theta;
                float t4 = t2 * t2;
                float thetaD = theta * (1.0 + _UrdfFisheye.x * t2 + _UrdfFisheye.y * t4 + _UrdfFisheye.z * t4 * t2 + _UrdfFisheye.w * t4 * t4);
                float s = r > 1e-8 ? thetaD / r : 1.0;
                xd = x * s;
                yd = y * s;
            }
            else
            {
                if (r2 > _UrdfGuard.z)
                {
                    return false;
                }
                float r4 = r2 * r2;
                float r6 = r4 * r2;
                float n = 1.0 + _UrdfRadialA.x * r2 + _UrdfRadialA.y * r4 + _UrdfRadialA.z * r6;
                float d = 1.0 + _UrdfRadialA.w * r2 + _UrdfRadialB.x * r4 + _UrdfRadialB.y * r6;
                if (d <= 1e-6 || n <= 1e-6)
                {
                    return false;
                }
                float radial = n / d;
                // d(r_d)/dr sign: ((n + 2 r^2 n') d - 2 r^2 n d') with n' = dn/d(r^2), d' = dd/d(r^2).
                float ns = _UrdfRadialA.x + 2.0 * _UrdfRadialA.y * r2 + 3.0 * _UrdfRadialA.z * r4;
                float ds = _UrdfRadialA.w + 2.0 * _UrdfRadialB.x * r2 + 3.0 * _UrdfRadialB.y * r4;
                float deriv = (n + 2.0 * r2 * ns) * d - 2.0 * r2 * n * ds;
                if (radial <= 0.2 || deriv <= 0.0)
                {
                    return false;
                }
                float a1 = 2.0 * x * y;
                xd = x * radial + _UrdfRadialB.z * a1 + _UrdfRadialB.w * (r2 + 2.0 * x * x) + _UrdfPrism.x * r2 + _UrdfPrism.y * r4;
                yd = y * radial + _UrdfRadialB.z * (r2 + 2.0 * y * y) + _UrdfRadialB.w * a1 + _UrdfPrism.z * r2 + _UrdfPrism.w * r4;
                if (_UrdfDepth.w > 0.5)
                {
                    float3 q = float3(xd, yd, 1.0);
                    float3 tq = float3(dot(_UrdfTilt0.xyz, q), dot(_UrdfTilt1.xyz, q), dot(_UrdfTilt2.xyz, q));
                    float inv = abs(tq.z) > 1e-8 ? 1.0 / tq.z : 1.0;
                    xd = tq.x * inv;
                    yd = tq.y * inv;
                }
            }
            float u = _UrdfIntrinsics.x * xd + _UrdfIntrinsics.z;
            float v = _UrdfIntrinsics.y * yd + _UrdfIntrinsics.w;
            if (_UrdfImage.z > 0.5)
            {
                u = _UrdfImage.x - 1.0 - u;
                v = _UrdfImage.y - 1.0 - v;
            }
            pix = float2(u, v);
            return true;
        }

        v2f vert(appdata v)
        {
            v2f o;
            float3 pc = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz;
            float2 pix;
            bool ok = UrdfProject(pc, pix);
            // Pixel centers: OpenCV pixel (u, v) covers [u - 0.5, u + 0.5].
            float2 vn = (pix + 0.5) / _UrdfImage.xy;
            float xN = _UrdfUvRect.x + vn.x * _UrdfUvRect.z;
            float yN = _UrdfUvRect.y + (1.0 - vn.y) * _UrdfUvRect.w;
            float d01 = saturate((pc.z - _UrdfDepth.x) / (_UrdfDepth.y - _UrdfDepth.x));
            if (!ok)
            {
                // Invalid vertex: park it far behind the near clip plane so the GPU clipper collapses any
                // triangle touching it onto its valid edge (no stretched / folded-back fly-away triangles);
                // the validity varying then discards the remaining sliver.
                xN = 0.5;
                yN = 0.5;
                d01 = -10000.0;
            }
            float clipZ = lerp(UNITY_NEAR_CLIP_VALUE, URDF_FAR_CLIP_VALUE, d01);
            o.pos = float4(xN * 2.0 - 1.0, (yN * 2.0 - 1.0) * _UrdfDepth.z, clipZ, 1.0);
            o.normalCam = mul((float3x3)unity_ObjectToWorld, v.normal);
            o.toCam = -pc;
            o.info = float3(vn, ok ? 1.0 : 0.0);
            return o;
        }

        void UrdfClip(v2f i)
        {
            // Validity (all three vertices valid -> exactly 1) and the view's own image rectangle.
            clip(i.info.z - 0.999);
            clip(i.info.x);
            clip(1.0 - i.info.x);
            clip(i.info.y);
            clip(1.0 - i.info.y);
        }

        fixed4 fragDepth(v2f i) : SV_Target
        {
            UrdfClip(i);
            return 0;
        }

        fixed4 fragShell(v2f i) : SV_Target
        {
            UrdfClip(i);
            float3 n = normalize(i.normalCam);
            float3 toCam = normalize(i.toCam);
            float ndv = saturate(abs(dot(n, toCam)));
            float facing = 1.0 - ndv;
            // Sharp Fresnel: high power keeps the interior a clean saturated fill, the narrow smoothstep band
            // turns the silhouette into a crisp, near-opaque outline.
            float fresnel = pow(facing, _RimShape.z);
            float silhouette = smoothstep(_RimShape.x, _RimShape.y, facing);
            float rimMix = saturate(fresnel * _RimShape.w + silhouette);
            // Mild shading only (0.85..1.0) so the fill never turns grey; colour stays fully saturated.
            float3 body = _GhostColor.rgb * (0.85 + 0.15 * ndv);
            float3 rgb = lerp(body, _RimColor.rgb, rimMix);
            float alpha = lerp(_GhostColor.a, _RimColor.a, rimMix);
            return fixed4(rgb, alpha);
        }
        ENDCG

        Pass
        {
            Name "URDF_ZPREPASS"
            ColorMask 0
            ZWrite On
            ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepth
            #pragma target 3.0
            ENDCG
        }

        Pass
        {
            Name "URDF_GHOST_SHELL"
            ZWrite Off
            ZTest Equal
            Blend One Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragShell
            #pragma target 3.0
            ENDCG
        }
    }
    Fallback Off
}
