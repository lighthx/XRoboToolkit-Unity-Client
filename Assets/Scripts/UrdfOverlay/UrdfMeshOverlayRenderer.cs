using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// Off-screen renderer of the URDF overlay for one video stream (layers 1 + 2 of the overlay; layer 3, the
    /// centerline / joint markers, is the UrdfJointMarkerGraphic UI layer).
    ///
    /// Per rendered video frame (only when the SEI frame metadata / calibration / toggle changes) it records one
    /// CommandBuffer:
    ///  1. Arm mask (<see cref="MaskTarget"/>, video-sized, depth 24, MSAA): for every view of the camera bound to the
    ///     port (SBS eyes share the texture through uv_rect, fragments outside the view rect are discarded) it uploads
    ///     the view's OpenCV lens model as globals and draws every visible arm / gripper link once with the flat
    ///     URDF_MASK pass (ZWrite On, ZTest LEqual): left arm + left gripper -> R, right arm + right gripper -> G,
    ///     nearest depth -> B. All links of one side merge into one seamless region (no per-link seams / screw holes).
    ///  2. Silhouette composite (<see cref="Target"/>, shown by the non-raycast RawImage): screen-space disc dilation
    ///     of the mask -> one crisp outline outside each whole side + soft dark contour shadow + very light flat tint,
    ///     neighborhood taps clamped to each view rect (no SBS mid-line seam).
    /// Vertex projection (OpenCV distortion, guards, image_rotation, uv_rect) happens in the vertex shader; the CPU only
    /// composes camera_from_mesh matrices from the C# FK (double precision). The active RenderTexture is restored after
    /// the command buffer. No per-frame managed allocations; nothing is rendered or kept alive while the overlay is off.
    /// </summary>
    public sealed class UrdfMeshOverlayRenderer : IDisposable
    {
        public const string ShaderResource = "UrdfOverlay/UrdfGhostMesh";
        public const string CompositeShaderResource = "UrdfOverlay/UrdfSilhouetteComposite";
        public const int MaskPassIndex = 0;
        public const int CompositePassIndex = 0;
        public const double FarPlaneMeters = 6.0;
        /// <summary>Camera depth range encoded in the mask B channel (URDF_MASK_DEPTH_RANGE in UrdfGhostMesh.shader).</summary>
        public const double MaskDepthRangeMeters = 2.5;

        /// <summary>Mask value per color slot (0 left arm, 1 left gripper -> R; 2 right arm, 3 right gripper -> G).</summary>
        public static readonly Vector4[] MaskChannels =
        {
            new Vector4(1f, 0f, 0f, 0f),
            new Vector4(1f, 0f, 0f, 0f),
            new Vector4(0f, 1f, 0f, 0f),
            new Vector4(0f, 1f, 0f, 0f),
        };

        private static readonly int MaskChannelId = Shader.PropertyToID("_MaskChannel");
        private static readonly int ViewRect0Id = Shader.PropertyToID("_UrdfViewRect0");
        private static readonly int ViewRect1Id = Shader.PropertyToID("_UrdfViewRect1");
        private static readonly int SilhouetteId = Shader.PropertyToID("_UrdfSilhouette");
        private static readonly int LineColorLId = Shader.PropertyToID("_UrdfLineColorL");
        private static readonly int LineColorRId = Shader.PropertyToID("_UrdfLineColorR");
        private static readonly int FillColorLId = Shader.PropertyToID("_UrdfFillColorL");
        private static readonly int FillColorRId = Shader.PropertyToID("_UrdfFillColorR");
        private static readonly int ShadowColorId = Shader.PropertyToID("_UrdfShadowColor");
        private static readonly int IntrinsicsId = Shader.PropertyToID("_UrdfIntrinsics");
        private static readonly int ImageId = Shader.PropertyToID("_UrdfImage");
        private static readonly int RadialAId = Shader.PropertyToID("_UrdfRadialA");
        private static readonly int RadialBId = Shader.PropertyToID("_UrdfRadialB");
        private static readonly int PrismId = Shader.PropertyToID("_UrdfPrism");
        private static readonly int FisheyeId = Shader.PropertyToID("_UrdfFisheye");
        private static readonly int GuardId = Shader.PropertyToID("_UrdfGuard");
        private static readonly int DepthId = Shader.PropertyToID("_UrdfDepth");
        private static readonly int Tilt0Id = Shader.PropertyToID("_UrdfTilt0");
        private static readonly int Tilt1Id = Shader.PropertyToID("_UrdfTilt1");
        private static readonly int Tilt2Id = Shader.PropertyToID("_UrdfTilt2");
        private static readonly int UvRectId = Shader.PropertyToID("_UrdfUvRect");

        private readonly UrdfMeshLibrary _library;
        private readonly Material _material;
        private readonly Material _compositeMaterial;
        private readonly CommandBuffer _cmd;
        private readonly MaterialPropertyBlock[] _blocks;
        private readonly Matrix4x4[] _matrices;
        private readonly int[] _drawItems;
        private readonly int[] _linkIndices;
        private UrdfForwardKinematics _indexedFk;

        /// <summary>Upper bound of the RT's larger side (the video texture size is used when smaller).</summary>
        public int MaxTextureDimension = 2560;
        /// <summary>MSAA samples of the mask RT (anti-aliased silhouettes; tile-based Adreno resolves on-chip).</summary>
        public int MsaaSamples = 4;

        /// <summary>Final overlay texture (straight alpha, mipmapped for clean minification in the headset).</summary>
        public RenderTexture Target { get; private set; }
        /// <summary>Layer-1 arm mask (R left, G right, B depth, A coverage).</summary>
        public RenderTexture MaskTarget { get; private set; }
        public UrdfMeshLibrary Library => _library;
        public Material Material => _material;
        public Material CompositeMaterial => _compositeMaterial;
        /// <summary>Outline / shadow widths in RT pixels of the last render.</summary>
        public Vector2 LastOutlinePx { get; private set; }
        public int LastViewsRendered { get; private set; }
        public int LastMeshesDrawn { get; private set; }
        public int LastMeshesCulled { get; private set; }
        public int LastTrianglesDrawn { get; private set; }
        public int RenderCount { get; private set; }

        /// <summary>+1 or -1: clip-space Y flip so the RT samples upright on UV-starts-at-top APIs (Metal/Vulkan/D3D).</summary>
        public static float RenderTargetFlipY => SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;

        public UrdfMeshOverlayRenderer(UrdfMeshLibrary library, Shader maskShader, Shader compositeShader)
        {
            _library = library ?? throw new ArgumentNullException(nameof(library));
            if (maskShader == null)
            {
                throw new ArgumentNullException(nameof(maskShader));
            }
            if (compositeShader == null)
            {
                throw new ArgumentNullException(nameof(compositeShader));
            }
            _material = new Material(maskShader) { name = "UrdfGhostMesh mask (runtime)", hideFlags = HideFlags.HideAndDontSave };
            _compositeMaterial = new Material(compositeShader) { name = "UrdfSilhouetteComposite (runtime)", hideFlags = HideFlags.HideAndDontSave };
            _cmd = new CommandBuffer { name = "URDF overlay mask + silhouette" };
            _blocks = new MaterialPropertyBlock[MaskChannels.Length];
            for (int i = 0; i < _blocks.Length; i++)
            {
                _blocks[i] = new MaterialPropertyBlock();
                _blocks[i].SetVector(MaskChannelId, MaskChannels[i]);
            }
            int n = library.Items.Count;
            _matrices = new Matrix4x4[n];
            _drawItems = new int[n];
            _linkIndices = new int[n];
        }

        /// <summary>Creates a renderer from the shared Resources mesh pack and shader (false -> skeleton fallback).</summary>
        public static bool TryCreate(out UrdfMeshOverlayRenderer renderer, out string error)
        {
            renderer = null;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                error = "no graphics device (batch -nographics)";
                return false;
            }
            if (!UrdfMeshLibrary.TryGetShared(out UrdfMeshLibrary library, out error))
            {
                return false;
            }
            if (library.Items.Count == 0)
            {
                error = "mesh pack contains no arm/gripper links";
                return false;
            }
            Shader shader = Resources.Load<Shader>(ShaderResource);
            if (shader == null || !shader.isSupported)
            {
                error = shader == null ? $"shader '{ShaderResource}' missing" : "UrdfGhostMesh shader not supported on this GPU";
                return false;
            }
            Shader composite = Resources.Load<Shader>(CompositeShaderResource);
            if (composite == null || !composite.isSupported)
            {
                error = composite == null ? $"shader '{CompositeShaderResource}' missing" : "UrdfSilhouetteComposite shader not supported on this GPU";
                return false;
            }
            renderer = new UrdfMeshOverlayRenderer(library, shader, composite);
            error = null;
            return true;
        }

        /// <summary>RT size covering the full video texture of the camera (all uv_rect views).</summary>
        public static void ComputeTargetSize(CameraDef camera, int maxDimension, out int width, out int height)
        {
            width = height = 0;
            if (camera == null || camera.Views.Count == 0)
            {
                return;
            }
            CameraViewDef v = camera.Views[0];
            double rw = v.UvRect[2] > 1e-6 ? v.UvRect[2] : 1.0;
            double rh = v.UvRect[3] > 1e-6 ? v.UvRect[3] : 1.0;
            double w = v.Width / rw;
            double h = v.Height / rh;
            double scale = Math.Min(1.0, maxDimension / Math.Max(w, h));
            width = Math.Max(16, (int)Math.Round(w * scale));
            height = Math.Max(16, (int)Math.Round(h * scale));
        }

        private void EnsureTarget(int width, int height)
        {
            int msaa = Mathf.Clamp(Mathf.ClosestPowerOfTwo(Math.Max(1, MsaaSamples)), 1, 8);
            if (Target != null && MaskTarget != null && Target.width == width && Target.height == height && MaskTarget.antiAliasing == msaa)
            {
                return;
            }
            ReleaseTarget();
            MaskTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = "UrdfArmMaskRT",
                antiAliasing = msaa,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                hideFlags = HideFlags.HideAndDontSave,
            };
            MaskTarget.Create();
            Target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = "UrdfSilhouetteOverlayRT",
                antiAliasing = 1,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = true,
                autoGenerateMips = true,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Target.Create();
        }

        /// <summary>Frees both RTs (overlay hidden / toggled off -> zero GPU memory and zero rendering).</summary>
        public void ReleaseTarget()
        {
            Target = DestroyRt(Target);
            MaskTarget = DestroyRt(MaskTarget);
        }

        private static RenderTexture DestroyRt(RenderTexture rt)
        {
            if (rt == null)
            {
                return null;
            }
            rt.Release();
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(rt);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(rt);
            }
            return null;
        }

        /// <summary>
        /// Renders the overlay for <paramref name="port"/> using the FK state of the last successful
        /// <see cref="CalibrationOverlayBuilder.Build"/> (link poses already computed for this frame).
        /// </summary>
        public bool Render(CalibrationOverlayBuilder builder, int port)
        {
            if (builder == null || builder.Bundle == null || builder.Kinematics == null)
            {
                return false;
            }
            return Render(builder, builder.Bundle.FindCamera(port), builder.Kinematics);
        }

        public bool Render(CalibrationOverlayBuilder builder, CameraDef camera, UrdfForwardKinematics fk)
        {
            LastViewsRendered = 0;
            LastMeshesDrawn = 0;
            LastMeshesCulled = 0;
            LastTrianglesDrawn = 0;
            if (camera == null || fk == null || camera.Views.Count == 0)
            {
                return false;
            }
            ComputeTargetSize(camera, MaxTextureDimension, out int width, out int height);
            EnsureTarget(width, height);
            CacheLinkIndices(fk);

            List<UrdfMeshRenderItem> items = _library.Items;
            _cmd.Clear();
            _cmd.SetRenderTarget(MaskTarget);
            _cmd.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
            for (int vi = 0; vi < camera.Views.Count; vi++)
            {
                CameraViewDef view = camera.Views[vi];
                if (!builder.TryGetModel(view, out CameraProjectionModel model) ||
                    !fk.TryGetLinkPose(view.OpticalLink, out RigidTransform worldFromOptical))
                {
                    continue;
                }
                RigidTransform cameraFromWorld = worldFromOptical.Inverse();
                SetViewGlobals(_cmd, model, view);

                int count = 0;
                for (int k = 0; k < items.Count; k++)
                {
                    if (!fk.TryGetLinkPose(_linkIndices[k], out RigidTransform worldFromLink))
                    {
                        continue;
                    }
                    UrdfMeshRenderItem item = items[k];
                    RigidTransform cameraFromLink = cameraFromWorld * worldFromLink;
                    if (IsCulled(model, cameraFromLink.TransformPoint(item.BoundsCenterLink), item.BoundsRadius))
                    {
                        LastMeshesCulled++;
                        continue;
                    }
                    _matrices[count] = UrdfMeshLibrary.ToMatrix(cameraFromLink * item.VisualOrigin, item.Scale);
                    _drawItems[count] = k;
                    count++;
                }
                // One flat depth-tested pass per mesh: the nearest surface of every pixel decides the side.
                for (int c = 0; c < count; c++)
                {
                    UrdfMeshRenderItem item = items[_drawItems[c]];
                    int slot = item.ColorSlot >= 0 ? item.ColorSlot % _blocks.Length : 0;
                    _cmd.DrawMesh(item.Mesh, _matrices[c], _material, 0, MaskPassIndex, _blocks[slot]);
                    LastTrianglesDrawn += item.Data.TriangleCount;
                }
                LastMeshesDrawn += count;
                LastViewsRendered++;
            }
            if (LastViewsRendered == 0)
            {
                return false;
            }
            SetCompositeGlobals(_cmd, camera, width, height);
            LastOutlinePx = OutlinePixels(width, height);
            _cmd.Blit(MaskTarget, Target, _compositeMaterial, CompositePassIndex);
            RenderTexture previous = RenderTexture.active;
            Graphics.ExecuteCommandBuffer(_cmd);
            RenderTexture.active = previous;
            RenderCount++;
            return true;
        }

        /// <summary>Outline / contour-shadow widths in pixels of a <paramref name="width"/> x <paramref name="height"/> overlay RT.</summary>
        public static Vector2 OutlinePixels(int width, int height)
        {
            float unit = UrdfOverlayStyle.UnitScale(width, height);
            return new Vector2(Mathf.Max(1.5f, UrdfOverlayStyle.OutlineWidthUnits * unit), Mathf.Max(1f, UrdfOverlayStyle.ShadowWidthUnits * unit));
        }

        private static void SetCompositeGlobals(CommandBuffer cmd, CameraDef camera, int width, int height)
        {
            Vector2 px = OutlinePixels(width, height);
            int views = Math.Min(2, camera.Views.Count);
            cmd.SetGlobalVector(ViewRect0Id, ViewRect(camera.Views[0]));
            cmd.SetGlobalVector(ViewRect1Id, views > 1 ? ViewRect(camera.Views[1]) : ViewRect(camera.Views[0]));
            float eps = (float)(UrdfOverlayStyle.DepthOwnershipEpsilonMeters / MaskDepthRangeMeters);
            cmd.SetGlobalVector(SilhouetteId, new Vector4(px.x, px.y, eps, views));
            cmd.SetGlobalVector(LineColorLId, UrdfOverlayStyle.LineColors[0]);
            cmd.SetGlobalVector(LineColorRId, UrdfOverlayStyle.LineColors[1]);
            cmd.SetGlobalVector(FillColorLId, UrdfOverlayStyle.FillColors[0]);
            cmd.SetGlobalVector(FillColorRId, UrdfOverlayStyle.FillColors[1]);
            cmd.SetGlobalVector(ShadowColorId, UrdfOverlayStyle.ShadowColor);
        }

        private static Vector4 ViewRect(CameraViewDef view)
        {
            double[] r = view.UvRect;
            return new Vector4((float)r[0], (float)r[1], (float)(r[0] + r[2]), (float)(r[1] + r[3]));
        }

        private void CacheLinkIndices(UrdfForwardKinematics fk)
        {
            if (ReferenceEquals(fk, _indexedFk))
            {
                return;
            }
            for (int k = 0; k < _library.Items.Count; k++)
            {
                _linkIndices[k] = fk.GetLinkIndex(_library.Items[k].LinkName);
            }
            _indexedFk = fk;
        }

        /// <summary>Bounding sphere fully behind the near plane or outside a 1.25x frustum guard plane.</summary>
        public static bool IsCulled(CameraProjectionModel model, Vec3d center, double radius)
        {
            if (center.Z + radius < CameraProjectionModel.NearPlaneMeters)
            {
                return true;
            }
            double gx = model.GuardX, gy = model.GuardY;
            double nx = Math.Sqrt(gx * gx + 1.0), ny = Math.Sqrt(gy * gy + 1.0);
            return (gx * center.Z - center.X) / nx < -radius ||
                   (gx * center.Z + center.X) / nx < -radius ||
                   (gy * center.Z - center.Y) / ny < -radius ||
                   (gy * center.Z + center.Y) / ny < -radius;
        }

        public static void SetViewGlobals(CommandBuffer cmd, CameraProjectionModel model, CameraViewDef view)
        {
            bool fisheye = model.Kind == DistortionKind.Equidistant;
            double maxR2 = double.IsInfinity(model.MaxValidRadius) ? 1e30 : model.MaxValidRadius * model.MaxValidRadius;
            double[] tilt = model.TiltMatrix;
            cmd.SetGlobalVector(IntrinsicsId, new Vector4((float)model.Fx, (float)model.Fy, (float)model.Cx, (float)model.Cy));
            cmd.SetGlobalVector(ImageId, new Vector4(model.Width, model.Height, model.ImageRotation == 180 ? 1f : 0f, fisheye ? 1f : 0f));
            cmd.SetGlobalVector(RadialAId, new Vector4((float)model.K1, (float)model.K2, (float)model.K3, (float)model.K4));
            cmd.SetGlobalVector(RadialBId, new Vector4((float)model.K5, (float)model.K6, (float)model.P1, (float)model.P2));
            cmd.SetGlobalVector(PrismId, new Vector4((float)model.S1, (float)model.S2, (float)model.S3, (float)model.S4));
            cmd.SetGlobalVector(FisheyeId, new Vector4((float)model.E1, (float)model.E2, (float)model.E3, (float)model.E4));
            cmd.SetGlobalVector(GuardId, new Vector4((float)model.GuardX, (float)model.GuardY, (float)Math.Min(maxR2, 1e30), (float)model.MaxValidTheta));
            cmd.SetGlobalVector(DepthId, new Vector4((float)CameraProjectionModel.NearPlaneMeters, (float)FarPlaneMeters, RenderTargetFlipY, model.HasTilt ? 1f : 0f));
            cmd.SetGlobalVector(Tilt0Id, new Vector4((float)tilt[0], (float)tilt[1], (float)tilt[2], 0f));
            cmd.SetGlobalVector(Tilt1Id, new Vector4((float)tilt[3], (float)tilt[4], (float)tilt[5], 0f));
            cmd.SetGlobalVector(Tilt2Id, new Vector4((float)tilt[6], (float)tilt[7], (float)tilt[8], 0f));
            double[] r = view.UvRect;
            cmd.SetGlobalVector(UvRectId, new Vector4((float)r[0], (float)r[1], (float)r[2], (float)r[3]));
        }

        public void Dispose()
        {
            ReleaseTarget();
            _cmd.Release();
            DestroyMaterial(_material);
            DestroyMaterial(_compositeMaterial);
        }

        private static void DestroyMaterial(Material material)
        {
            if (material == null)
            {
                return;
            }
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(material);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(material);
            }
        }
    }
}
