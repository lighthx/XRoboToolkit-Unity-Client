using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// Off-screen renderer of the translucent 3D URDF "ghost" overlay for one video stream.
    ///
    /// Per rendered video frame (only when the SEI frame metadata / calibration / toggle changes) it
    /// records one CommandBuffer into a RenderTexture covering the whole video texture: for every view
    /// of the camera bound to the port (SBS eyes share the texture through uv_rect) it uploads the
    /// view's OpenCV lens model as globals, then draws every visible arm / gripper link twice:
    /// pass 0 depth-only Z-prepass, pass 1 translucent Fresnel shell with ZTest Equal. Vertex
    /// projection (OpenCV distortion, guards, image_rotation, uv_rect) happens in the vertex shader;
    /// the CPU only composes camera_from_mesh matrices from the C# FK (double precision).
    /// No per-frame managed allocations; nothing is rendered or kept alive while the overlay is off.
    /// </summary>
    public sealed class UrdfMeshOverlayRenderer : IDisposable
    {
        public const string ShaderResource = "UrdfOverlay/UrdfGhostMesh";
        public const int PrepassIndex = 0;
        public const int ShellPassIndex = 1;
        public const double FarPlaneMeters = 6.0;

        /// <summary>
        /// High-contrast shell fill per slot (0 left arm, 1 left gripper, 2 right arm, 3 right gripper):
        /// left side fluorescent orange #FF4500, right side vivid magenta #FF00A8. Fill alpha stays inside
        /// 0.34-0.42 so the colour reads as a saturated translucent solid (never grey / white wash-out).
        /// </summary>
        public static readonly Color[] ShellColors =
        {
            new Color(1.000f, 0.271f, 0.000f, 0.36f), // left_arm      #FF4500
            new Color(1.000f, 0.271f, 0.000f, 0.40f), // left_gripper  #FF4500 (slightly denser over black Dex1 fingers)
            new Color(1.000f, 0.000f, 0.659f, 0.36f), // right_arm     #FF00A8
            new Color(1.000f, 0.000f, 0.659f, 0.40f), // right_gripper #FF00A8
        };

        /// <summary>Sharp near-opaque Fresnel outline per slot: #FF7A00 / #FF9E2C (left), #FF4FD0 / #FF80DF (right).</summary>
        public static readonly Color[] RimColors =
        {
            new Color(1.000f, 0.478f, 0.000f, 0.95f), // #FF7A00
            new Color(1.000f, 0.620f, 0.173f, 0.95f), // #FF9E2C
            new Color(1.000f, 0.310f, 0.816f, 0.95f), // #FF4FD0
            new Color(1.000f, 0.502f, 0.875f, 0.95f), // #FF80DF
        };

        /// <summary>Fresnel edge shape: silhouette band start / end (in 1 - |n.v|), Fresnel power, Fresnel gain.</summary>
        public static readonly Vector4 RimShape = new Vector4(0.58f, 0.74f, 3.0f, 0.55f);

        private static readonly int GhostColorId = Shader.PropertyToID("_GhostColor");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
        private static readonly int RimShapeId = Shader.PropertyToID("_RimShape");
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
        private readonly CommandBuffer _cmd;
        private readonly MaterialPropertyBlock[] _blocks;
        private readonly Matrix4x4[] _matrices;
        private readonly int[] _drawItems;
        private readonly int[] _linkIndices;
        private UrdfForwardKinematics _indexedFk;

        /// <summary>Upper bound of the RT's larger side (the video texture size is used when smaller).</summary>
        public int MaxTextureDimension = 2560;
        /// <summary>MSAA samples of the overlay RT (tile-based Adreno resolves on-chip).</summary>
        public int MsaaSamples = 4;

        public RenderTexture Target { get; private set; }
        public UrdfMeshLibrary Library => _library;
        public Material Material => _material;
        public int LastViewsRendered { get; private set; }
        public int LastMeshesDrawn { get; private set; }
        public int LastMeshesCulled { get; private set; }
        public int LastTrianglesDrawn { get; private set; }
        public int RenderCount { get; private set; }

        /// <summary>+1 or -1: clip-space Y flip so the RT samples upright on UV-starts-at-top APIs (Metal/Vulkan/D3D).</summary>
        public static float RenderTargetFlipY => SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;

        public UrdfMeshOverlayRenderer(UrdfMeshLibrary library, Shader shader)
        {
            _library = library ?? throw new ArgumentNullException(nameof(library));
            if (shader == null)
            {
                throw new ArgumentNullException(nameof(shader));
            }
            _material = new Material(shader) { name = "UrdfGhostMesh (runtime)", hideFlags = HideFlags.HideAndDontSave };
            _cmd = new CommandBuffer { name = "URDF 3D overlay" };
            _blocks = new MaterialPropertyBlock[ShellColors.Length];
            for (int i = 0; i < _blocks.Length; i++)
            {
                _blocks[i] = new MaterialPropertyBlock();
                _blocks[i].SetColor(GhostColorId, ShellColors[i]);
                _blocks[i].SetColor(RimColorId, RimColors[i]);
                _blocks[i].SetVector(RimShapeId, RimShape);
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
            renderer = new UrdfMeshOverlayRenderer(library, shader);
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
            if (Target != null && Target.width == width && Target.height == height && Target.antiAliasing == msaa)
            {
                return;
            }
            ReleaseTarget();
            Target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = "UrdfMeshOverlayRT",
                antiAliasing = msaa,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Target.Create();
        }

        /// <summary>Frees the RT (overlay hidden / toggled off -> zero GPU memory and zero rendering).</summary>
        public void ReleaseTarget()
        {
            if (Target == null)
            {
                return;
            }
            Target.Release();
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(Target);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(Target);
            }
            Target = null;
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
            _cmd.SetRenderTarget(Target);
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
                // Pass 0 for every mesh first so pass 1 only ever shades the globally nearest surface.
                for (int c = 0; c < count; c++)
                {
                    _cmd.DrawMesh(items[_drawItems[c]].Mesh, _matrices[c], _material, 0, PrepassIndex);
                }
                for (int c = 0; c < count; c++)
                {
                    UrdfMeshRenderItem item = items[_drawItems[c]];
                    _cmd.DrawMesh(item.Mesh, _matrices[c], _material, 0, ShellPassIndex, _blocks[item.ColorSlot % _blocks.Length]);
                    LastTrianglesDrawn += item.Data.TriangleCount;
                }
                LastMeshesDrawn += count;
                LastViewsRendered++;
            }
            if (LastViewsRendered == 0)
            {
                return false;
            }
            Graphics.ExecuteCommandBuffer(_cmd);
            RenderCount++;
            return true;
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
            if (_material != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(_material);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(_material);
                }
            }
        }
    }
}
