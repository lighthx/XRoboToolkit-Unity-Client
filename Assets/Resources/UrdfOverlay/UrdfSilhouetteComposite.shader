// URDF overlay, layer 2: screen-space unified silhouette composite.
//
// Input (_MainTex) is the per-side arm mask written by UrdfGhostMesh.shader (URDF_MASK pass, MSAA-resolved):
//   R = left side coverage (left arm + left gripper), G = right side coverage, B = depth / 2.5 m * coverage, A = coverage.
// Output is the final straight-alpha overlay texture shown by the non-raycast RawImage over the raw video:
//   - inside a side: one flat, very light translucent tint (no lighting, no internal lines / seams);
//   - outside the whole side silhouette only: a crisp, near-opaque outline of the side color (2D morphological
//     disc dilation of the mask, smoothstep anti-aliased) followed by a ~1 unit soft dark contour shadow so the
//     line stays clean on white floors / walls;
//   - where the two sides touch, the nearer side owns the boundary (its outline is drawn over the farther side,
//     the farther side's outline is suppressed on the nearer side's pixels) using the mask depth channel.
// Every neighborhood tap is clamped into the pixel's own view rect (SBS eyes: _UrdfViewRect0 / 1), so an eye
// never sees the other eye's mask: zero seam lines at the SBS mid line or along the image border.
// Cost: 25 taps for pixels far from any silhouette (early out), 53 taps near silhouettes; runs only when a new
// video frame / FK state is rendered (not per display frame), GLES3 / Metal / Vulkan friendly (no derivatives).
Shader "XRoboToolkit/UrdfSilhouetteComposite"
{
    Properties
    {
        _MainTex ("Arm mask (R left, G right, B depth, A coverage)", 2D) = "black" {}
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" "PreviewType" = "Plane" }

        Pass
        {
            Name "URDF_SILHOUETTE"
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One Zero

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            // Own vertex stage instead of UnityCG's image-effect helper (its half-precision uv becomes "mediump vec2" in GLSL ES
            // 3.00, which on Adreno rounds the 2560 px SBS mid line (u = 0.5001953125 -> 0.5) into the left eye and
            // collapses right-eye columns onto repeated uv steps). A float2 varying is emitted as highp.
            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            // Globals set by UrdfMeshOverlayRenderer (CommandBuffer.SetGlobal*).
            float4 _UrdfViewRect0;    // view 0 rect in uv: xMin, yMin, xMax, yMax
            float4 _UrdfViewRect1;    // view 1 rect (SBS right eye); ignored when _UrdfSilhouette.w < 1.5
            float4 _UrdfSilhouette;   // outline width px, shadow width px, depth epsilon (encoded), view count
            float4 _UrdfLineColorL;   // rgb + outline alpha (left side)
            float4 _UrdfLineColorR;   // rgb + outline alpha (right side)
            float4 _UrdfFillColorL;   // rgb + fill alpha (left side)
            float4 _UrdfFillColorR;   // rgb + fill alpha (right side)
            float4 _UrdfShadowColor;  // rgb + contour shadow alpha

            float4 Fetch(float2 uv, float4 clampRect)
            {
                return tex2Dlod(_MainTex, float4(clamp(uv, clampRect.xy, clampRect.zw), 0.0, 0.0));
            }

            // n taps on a circle of radius rUv (uv units, isotropic in pixels): per-side max coverage and the
            // nearest depth of the taps that are mostly covered by that side.
            void Ring(float2 uv, float2 rUv, int n, float phase, float4 clampRect, inout float2 mx, inout float2 zmin)
            {
                float stepAngle = 6.28318530718 / n;
                float2 rot = float2(cos(stepAngle), sin(stepAngle));
                float2 d = float2(cos(phase * stepAngle), sin(phase * stepAngle));
                for (int k = 0; k < n; k++)
                {
                    float4 m = Fetch(uv + d * rUv, clampRect);
                    mx = max(mx, m.rg);
                    float z = m.a > 0.01 ? m.b / m.a : 1.0;
                    zmin = float2(m.r > 0.5 ? min(zmin.x, z) : zmin.x, m.g > 0.5 ? min(zmin.y, z) : zmin.y);
                    d = float2(d.x * rot.x - d.y * rot.y, d.x * rot.y + d.y * rot.x);
                }
            }

            // Pixel -> view: y inclusive; x half-open [xMin, xMax) when several views share the texture, so the SBS mid
            // line belongs to exactly one eye (single view: inclusive).
            bool InView(float2 uv, float4 r, bool multi)
            {
                bool inX = uv.x >= r.x && (multi ? uv.x < r.z : uv.x <= r.z);
                return inX && uv.y >= r.y && uv.y <= r.w;
            }

            fixed4 Transparent()
            {
                // Dark rgb under alpha 0 keeps mip / bilinear minification fringes on the shadow side.
                return fixed4(_UrdfShadowColor.rgb, 0.0);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                bool multi = _UrdfSilhouette.w > 1.5;
                float4 rect = _UrdfViewRect0;
                if (!InView(uv, rect, multi))
                {
                    if (!multi || !InView(uv, _UrdfViewRect1, multi))
                    {
                        return Transparent();
                    }
                    rect = _UrdfViewRect1;
                }
                float2 texel = _MainTex_TexelSize.xy;
                float4 clampRect = float4(rect.xy + 0.5 * texel, rect.zw - 0.5 * texel);
                float lineR = _UrdfSilhouette.x;
                float shadowR = _UrdfSilhouette.y;

                float4 c = Fetch(uv, clampRect);
                float zc = c.a > 0.01 ? c.b / c.a : 1.0;
                float2 lineMx = c.rg;
                float2 lineZ = float2(c.r > 0.5 ? zc : 1.0, c.g > 0.5 ? zc : 1.0);
                float2 outerMx = float2(0.0, 0.0);
                float2 unusedZ = float2(1.0, 1.0);

                // Probe: half line radius (8 taps) + outer shadow radius 1.2 S (16 taps, rotated half a step).
                Ring(uv, 0.5 * lineR * texel, 8, 0.5, clampRect, lineMx, lineZ);
                Ring(uv, (lineR + 1.2 * shadowR) * texel, 16, 0.5, clampRect, outerMx, unusedZ);
                float2 nearMx = max(lineMx, outerMx);
                if (max(nearMx.x, nearMx.y) < 0.002)
                {
                    return Transparent();
                }
                if (c.r > 0.998 && nearMx.y < 0.002)
                {
                    return fixed4(_UrdfFillColorL.rgb, _UrdfFillColorL.a);
                }
                if (c.g > 0.998 && nearMx.x < 0.002)
                {
                    return fixed4(_UrdfFillColorR.rgb, _UrdfFillColorR.a);
                }

                // Near a silhouette: full line radius (16 taps) + mid shadow radius 0.6 S (12 taps).
                float2 midMx = float2(0.0, 0.0);
                Ring(uv, lineR * texel, 16, 0.0, clampRect, lineMx, lineZ);
                Ring(uv, (lineR + 0.6 * shadowR) * texel, 12, 0.25, clampRect, midMx, unusedZ);

                // Outline band = dilated side coverage minus own coverage (only OUTSIDE the side silhouette).
                float2 lineEdge = smoothstep(0.05, 0.95, lineMx);
                float2 lineBand = saturate(lineEdge - c.rg);
                // Depth ownership: a side's outline / shadow is not drawn over the other side where that side is nearer.
                float eps = _UrdfSilhouette.z;
                float2 allow = float2(1.0 - c.g * (zc < lineZ.x - eps ? 1.0 : 0.0),
                                      1.0 - c.r * (zc < lineZ.y - eps ? 1.0 : 0.0));
                float wL = lineBand.x * allow.x;
                float wR = lineBand.y * allow.y;
                if (wL > 0.0 && wR > 0.0)
                {
                    if (lineZ.x <= lineZ.y)
                    {
                        wR *= 1.0 - wL;
                    }
                    else
                    {
                        wL *= 1.0 - wR;
                    }
                }
                // Soft contour shadow under and just outside the outline (full strength up to 0.6 S, half up to 1.2 S): the outline's outer anti-aliased edge blends into dark instead of the bright background.
                float2 shadowEdge = 0.5 * (smoothstep(0.05, 0.95, midMx) + smoothstep(0.05, 0.95, outerMx));
                float2 shadowBand = max(shadowEdge, lineEdge) * (1.0 - c.rg) * allow;
                float shadow = max(shadowBand.x, shadowBand.y);

                // Fill (flat light tint of the side covering this pixel).
                float cov = c.r + c.g;
                float fillA = _UrdfFillColorL.a * c.r + _UrdfFillColorR.a * c.g;
                float3 fillRgb = cov > 1e-4 ? (c.r * _UrdfFillColorL.rgb + c.g * _UrdfFillColorR.rgb) / cov : _UrdfFillColorL.rgb;

                // Premultiplied "over": fill, then contour shadow, then outline.
                float3 acc = fillRgb * fillA;
                float a = fillA;
                float sa = _UrdfShadowColor.a * shadow;
                acc = _UrdfShadowColor.rgb * sa + acc * (1.0 - sa);
                a = sa + a * (1.0 - sa);
                float w = wL + wR;
                if (w > 1e-4)
                {
                    float3 lineRgb = (wL * _UrdfLineColorL.rgb + wR * _UrdfLineColorR.rgb) / w;
                    float la = saturate(w) * (wL * _UrdfLineColorL.a + wR * _UrdfLineColorR.a) / w;
                    acc = lineRgb * la + acc * (1.0 - la);
                    a = la + a * (1.0 - la);
                }
                return a > 1e-4 ? fixed4(acc / a, a) : Transparent();
            }
            ENDCG
        }
    }
    Fallback Off
}
