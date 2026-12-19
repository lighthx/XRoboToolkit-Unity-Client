using System;

namespace XRoboToolkit.UrdfOverlay
{
    public enum DistortionKind
    {
        /// <summary>OpenCV pinhole: plumb_bob / rational_polynomial (4/5/8/12/14 coefficients).</summary>
        Pinhole,
        /// <summary>OpenCV fisheye equidistant (k1..k4).</summary>
        Equidistant,
    }

    /// <summary>
    /// OpenCV-compatible camera projection for one CALIB_BUNDLE view
    /// (pico-urdf-overlay-protocol-v1.md section 2.2.3). Camera optical frame is the
    /// OpenCV right-handed frame (+X right, +Y down, +Z forward).
    /// </summary>
    public sealed class CameraProjectionModel
    {
        /// <summary>
        /// Near plane for every overlay path (skeleton + 3D mesh). 4 cm keeps camera-mount links such as
        /// d435_link (z = 0.0278 m in front of calibrated_head_optical) from being dragged into the image.
        /// </summary>
        public const double NearPlaneMeters = 0.04;
        public const double FisheyeMaxTheta = 1.55;
        /// <summary>Overlay frustum guard: undistorted |x/z|, |y/z| limited to 1.25x the image half-extent.</summary>
        public const double FrustumGuardScale = 1.25;
        /// <summary>Minimum Brown-Conrady radial factor accepted by the overlay guard (fold-back protection).</summary>
        public const double MinRadialFactor = 0.2;
        private const double PinholeScanMaxRadius = 8.0;
        private const double PinholeScanStep = 0.0005;
        private const double FisheyeScanStep = 0.0005;

        public double Fx { get; private set; }
        public double Fy { get; private set; }
        public double Cx { get; private set; }
        public double Cy { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public int ImageRotation { get; private set; }
        public DistortionKind Kind { get; private set; }
        public string ModelName { get; private set; }

        // Pinhole coefficients (OpenCV order k1,k2,p1,p2,k3,k4,k5,k6,s1,s2,s3,s4,tx,ty).
        private double _k1, _k2, _p1, _p2, _k3, _k4, _k5, _k6, _s1, _s2, _s3, _s4;
        private bool _hasTilt;
        private double _t00, _t01, _t02, _t10, _t11, _t12, _t20, _t21, _t22;

        // Fisheye coefficients.
        private double _e1, _e2, _e3, _e4;

        /// <summary>Largest undistorted normalized radius (pinhole) inside the monotonic distortion domain.</summary>
        public double MaxValidRadius { get; private set; }
        /// <summary>Largest incidence angle (fisheye) inside the monotonic distortion domain (&lt;= 1.55 rad).</summary>
        public double MaxValidTheta { get; private set; }
        public bool HasDistortion { get; private set; }

        /// <summary>Overlay frustum guard on undistorted normalized x (|x/z| limit).</summary>
        public double GuardX { get; private set; }
        /// <summary>Overlay frustum guard on undistorted normalized y (|y/z| limit).</summary>
        public double GuardY { get; private set; }

        // Coefficient accessors (GPU parameter upload for the 3D mesh vertex shader).
        public double K1 => _k1;
        public double K2 => _k2;
        public double K3 => _k3;
        public double K4 => _k4;
        public double K5 => _k5;
        public double K6 => _k6;
        public double P1 => _p1;
        public double P2 => _p2;
        public double S1 => _s1;
        public double S2 => _s2;
        public double S3 => _s3;
        public double S4 => _s4;
        public double E1 => _e1;
        public double E2 => _e2;
        public double E3 => _e3;
        public double E4 => _e4;
        public bool HasTilt => _hasTilt;

        /// <summary>Row-major 3x3 tilt projection matrix (identity when no tilt coefficients).</summary>
        public double[] TiltMatrix => _tiltMatrix ?? (_tiltMatrix = _hasTilt
            ? new[] { _t00, _t01, _t02, _t10, _t11, _t12, _t20, _t21, _t22 }
            : new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 });

        private double[] _tiltMatrix;

        public static bool TryCreate(CameraViewDef view, out CameraProjectionModel model, out string error)
        {
            model = null;
            error = null;
            if (view == null)
            {
                error = "view is null";
                return false;
            }
            if (view.Width <= 0 || view.Height <= 0)
            {
                error = $"invalid image size {view.Width}x{view.Height}";
                return false;
            }
            if (view.K == null || view.K.Length != 9 || view.K[0] <= 0 || view.K[4] <= 0)
            {
                error = "invalid K";
                return false;
            }
            int rotation = ((view.ImageRotation % 360) + 360) % 360;
            if (rotation != 0 && rotation != 180)
            {
                error = $"unsupported image_rotation {view.ImageRotation}";
                return false;
            }

            double[] d = view.D ?? new double[0];
            CameraProjectionModel m = new CameraProjectionModel
            {
                Fx = view.K[0],
                Fy = view.K[4],
                Cx = view.K[2],
                Cy = view.K[5],
                Width = view.Width,
                Height = view.Height,
                ImageRotation = rotation,
                ModelName = view.DistortionModel ?? string.Empty,
            };

            switch (m.ModelName)
            {
                case "equidistant":
                case "fisheye":
                case "kannala_brandt":
                    if (d.Length != 0 && d.Length != 4)
                    {
                        error = $"equidistant model expects 4 coefficients, got {d.Length}";
                        return false;
                    }
                    m.Kind = DistortionKind.Equidistant;
                    m._e1 = Coef(d, 0);
                    m._e2 = Coef(d, 1);
                    m._e3 = Coef(d, 2);
                    m._e4 = Coef(d, 3);
                    m.HasDistortion = m._e1 != 0 || m._e2 != 0 || m._e3 != 0 || m._e4 != 0;
                    m.MaxValidTheta = m.ComputeFisheyeMaxTheta();
                    m.MaxValidRadius = Math.Tan(m.MaxValidTheta);
                    break;
                case "":
                case "plumb_bob":
                case "rational_polynomial":
                case "radtan":
                case "pinhole":
                    if (d.Length != 0 && d.Length != 4 && d.Length != 5 && d.Length != 8 && d.Length != 12 && d.Length != 14)
                    {
                        error = $"pinhole model expects 4/5/8/12/14 coefficients, got {d.Length}";
                        return false;
                    }
                    m.Kind = DistortionKind.Pinhole;
                    m._k1 = Coef(d, 0);
                    m._k2 = Coef(d, 1);
                    m._p1 = Coef(d, 2);
                    m._p2 = Coef(d, 3);
                    m._k3 = Coef(d, 4);
                    m._k4 = Coef(d, 5);
                    m._k5 = Coef(d, 6);
                    m._k6 = Coef(d, 7);
                    m._s1 = Coef(d, 8);
                    m._s2 = Coef(d, 9);
                    m._s3 = Coef(d, 10);
                    m._s4 = Coef(d, 11);
                    double tauX = Coef(d, 12);
                    double tauY = Coef(d, 13);
                    m.HasDistortion = false;
                    for (int i = 0; i < d.Length; i++)
                    {
                        m.HasDistortion |= d[i] != 0;
                    }
                    if (tauX != 0 || tauY != 0)
                    {
                        m.SetTilt(tauX, tauY);
                    }
                    m.MaxValidRadius = m.ComputePinholeMaxRadius();
                    m.MaxValidTheta = Math.Atan(m.MaxValidRadius);
                    break;
                default:
                    error = $"unsupported distortion_model '{view.DistortionModel}'";
                    return false;
            }

            m.GuardX = FrustumGuardScale * Math.Max(m.Cx, m.Width - m.Cx) / m.Fx;
            m.GuardY = FrustumGuardScale * Math.Max(m.Cy, m.Height - m.Cy) / m.Fy;
            if (m.Kind == DistortionKind.Equidistant)
            {
                // Fisheye images can legitimately cover > 90 deg; the guard follows the angular domain instead.
                double t = Math.Tan(Math.Min(m.MaxValidTheta, FisheyeMaxTheta));
                m.GuardX = Math.Max(m.GuardX, t);
                m.GuardY = Math.Max(m.GuardY, t);
            }
            model = m;
            return true;
        }

        private static double Coef(double[] d, int i) => i < d.Length ? d[i] : 0.0;

        /// <summary>OpenCV computeTiltProjectionMatrix(tauX, tauY).</summary>
        private void SetTilt(double tauX, double tauY)
        {
            double cX = Math.Cos(tauX), sX = Math.Sin(tauX), cY = Math.Cos(tauY), sY = Math.Sin(tauY);
            // matRotXY = RotY * RotX with RotX = [[1,0,0],[0,cX,sX],[0,-sX,cX]], RotY = [[cY,0,-sY],[0,1,0],[sY,0,cY]]
            double r00 = cY, r01 = sY * sX, r02 = -sY * cX;
            double r10 = 0, r11 = cX, r12 = sX;
            double r20 = sY, r21 = -cY * sX, r22 = cY * cX;
            // matProjZ = [[r22,0,-r02],[0,r22,-r12],[0,0,1]]; matTilt = matProjZ * matRotXY
            _t00 = r22 * r00 - r02 * r20;
            _t01 = r22 * r01 - r02 * r21;
            _t02 = r22 * r02 - r02 * r22;
            _t10 = r22 * r10 - r12 * r20;
            _t11 = r22 * r11 - r12 * r21;
            _t12 = r22 * r12 - r12 * r22;
            _t20 = r20;
            _t21 = r21;
            _t22 = r22;
            _hasTilt = true;
        }

        private double RadialFactor(double r2, out bool valid)
        {
            double r4 = r2 * r2, r6 = r4 * r2;
            double num = 1 + _k1 * r2 + _k2 * r4 + _k3 * r6;
            double den = 1 + _k4 * r2 + _k5 * r4 + _k6 * r6;
            valid = den > 1e-9 && num > 1e-9;
            return valid ? num / den : 0;
        }

        /// <summary>
        /// d(r_d)/dr for the rational radial model r_d = r * N(r^2) / D(r^2)
        /// (reduces to 1 + 3 k1 r^2 + 5 k2 r^4 + 7 k3 r^6 for plumb_bob).
        /// </summary>
        public double RadialDerivative(double r2)
        {
            double r4 = r2 * r2, r6 = r4 * r2;
            double n = 1 + _k1 * r2 + _k2 * r4 + _k3 * r6;
            double d = 1 + _k4 * r2 + _k5 * r4 + _k6 * r6;
            double ns = _k1 + 2 * _k2 * r2 + 3 * _k3 * r4;
            double ds = _k4 + 2 * _k5 * r2 + 3 * _k6 * r4;
            if (Math.Abs(d) < 1e-12)
            {
                return double.NaN;
            }
            return ((n + 2 * r2 * ns) * d - 2 * r2 * n * ds) / (d * d);
        }

        /// <summary>
        /// Overlay-grade validity of an undistorted normalized point: inside the 1.25x frustum guard,
        /// inside the monotonic distortion domain, radial factor &gt; 0.2 and d(r_d)/dr &gt; 0
        /// (Brown-Conrady fold-back protection for near-camera / extreme off-axis geometry).
        /// </summary>
        public bool IsInsideOverlayDomain(double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y) || Math.Abs(x) > GuardX || Math.Abs(y) > GuardY)
            {
                return false;
            }
            if (Kind == DistortionKind.Equidistant)
            {
                return Math.Atan(Math.Sqrt(x * x + y * y)) <= MaxValidTheta;
            }
            double r2 = x * x + y * y;
            if (r2 > MaxValidRadius * MaxValidRadius)
            {
                return false;
            }
            double radial = RadialFactor(r2, out bool valid);
            return valid && radial > MinRadialFactor && RadialDerivative(r2) > 0;
        }

        /// <summary>
        /// Overlay projection: near plane + frustum guard + distortion fold-back guard, then the exact
        /// OpenCV projection. Used by every overlay primitive (skeleton fallback and CPU references of the
        /// 3D mesh shader); <see cref="TryProjectCameraPoint"/> stays the unguarded OpenCV reference.
        /// </summary>
        public bool TryProjectOverlayPoint(Vec3d pc, out double u, out double v)
        {
            u = v = 0;
            if (!(pc.Z >= NearPlaneMeters - 1e-9))
            {
                return false;
            }
            if (!IsInsideOverlayDomain(pc.X / pc.Z, pc.Y / pc.Z))
            {
                return false;
            }
            return TryProjectCameraPoint(pc, out u, out v);
        }

        /// <summary>
        /// Clips a camera-frame segment to the overlay frustum (near plane and the four 1.25x guard planes
        /// through the optical center). Returns false when nothing remains.
        /// </summary>
        public bool ClipSegmentToOverlayFrustum(ref Vec3d a, ref Vec3d b)
        {
            double t0 = 0, t1 = 1;
            Vec3d d = b - a;
            // Each plane: f(p) = nx*x + ny*y + nz*z + w >= 0 inside.
            if (!ClipPlane(0, 0, 1, -NearPlaneMeters, a, d, ref t0, ref t1) ||
                !ClipPlane(-1, 0, GuardX, 0, a, d, ref t0, ref t1) ||
                !ClipPlane(1, 0, GuardX, 0, a, d, ref t0, ref t1) ||
                !ClipPlane(0, -1, GuardY, 0, a, d, ref t0, ref t1) ||
                !ClipPlane(0, 1, GuardY, 0, a, d, ref t0, ref t1))
            {
                return false;
            }
            Vec3d na = a + d * t0;
            Vec3d nb = a + d * t1;
            a = na;
            b = nb;
            return true;
        }

        private static bool ClipPlane(double nx, double ny, double nz, double w, Vec3d a, Vec3d d, ref double t0, ref double t1)
        {
            double fa = nx * a.X + ny * a.Y + nz * a.Z + w;
            double fd = nx * d.X + ny * d.Y + nz * d.Z;
            if (Math.Abs(fd) < 1e-15)
            {
                return fa >= 0;
            }
            double t = -fa / fd;
            if (fd > 0)
            {
                if (t > t0)
                {
                    t0 = t;
                }
            }
            else if (t < t1)
            {
                t1 = t;
            }
            return t0 <= t1;
        }

        /// <summary>
        /// Scans the radial mapping r_d(r) = r * radial(r) and returns the radius where it stops being
        /// strictly increasing (wide-angle fold-back guard). Tangential/prism terms are small corrections.
        /// </summary>
        private double ComputePinholeMaxRadius()
        {
            if (_k1 == 0 && _k2 == 0 && _k3 == 0 && _k4 == 0 && _k5 == 0 && _k6 == 0)
            {
                return double.PositiveInfinity;
            }
            double prev = 0;
            for (double r = PinholeScanStep; r <= PinholeScanMaxRadius; r += PinholeScanStep)
            {
                double radial = RadialFactor(r * r, out bool valid);
                double rd = r * radial;
                if (!valid || rd <= prev)
                {
                    return Math.Max(0.0, r - PinholeScanStep);
                }
                prev = rd;
            }
            return PinholeScanMaxRadius;
        }

        private double ThetaD(double theta)
        {
            double t2 = theta * theta, t4 = t2 * t2, t6 = t4 * t2, t8 = t4 * t4;
            return theta * (1 + _e1 * t2 + _e2 * t4 + _e3 * t6 + _e4 * t8);
        }

        private double ComputeFisheyeMaxTheta()
        {
            double prev = 0;
            for (double t = FisheyeScanStep; t <= FisheyeMaxTheta + 1e-12; t += FisheyeScanStep)
            {
                double td = ThetaD(t);
                if (td <= prev)
                {
                    return Math.Max(0.0, t - FisheyeScanStep);
                }
                prev = td;
            }
            return FisheyeMaxTheta;
        }

        /// <summary>Applies the lens model to undistorted normalized coordinates (x = X/Z, y = Y/Z).</summary>
        public bool TryDistortNormalized(double x, double y, out double xd, out double yd)
        {
            xd = yd = 0;
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
            {
                return false;
            }
            double r2 = x * x + y * y;
            if (Kind == DistortionKind.Equidistant)
            {
                double r = Math.Sqrt(r2);
                if (r < 1e-8)
                {
                    xd = x;
                    yd = y;
                    return true;
                }
                double theta = Math.Atan(r);
                if (theta > MaxValidTheta)
                {
                    return false;
                }
                double scale = ThetaD(theta) / r;
                xd = scale * x;
                yd = scale * y;
                return true;
            }

            if (r2 > MaxValidRadius * MaxValidRadius)
            {
                return false;
            }
            double radial = RadialFactor(r2, out bool valid);
            if (!valid)
            {
                return false;
            }
            double r4 = r2 * r2;
            double a1 = 2 * x * y;
            double a2 = r2 + 2 * x * x;
            double a3 = r2 + 2 * y * y;
            xd = x * radial + _p1 * a1 + _p2 * a2 + _s1 * r2 + _s2 * r4;
            yd = y * radial + _p1 * a3 + _p2 * a1 + _s3 * r2 + _s4 * r4;
            if (_hasTilt)
            {
                double tx = _t00 * xd + _t01 * yd + _t02;
                double ty = _t10 * xd + _t11 * yd + _t12;
                double tz = _t20 * xd + _t21 * yd + _t22;
                double inv = tz != 0 ? 1.0 / tz : 1.0;
                xd = inv * tx;
                yd = inv * ty;
            }
            return true;
        }

        /// <summary>
        /// Projects a camera-frame point to stream pixel coordinates (after image_rotation).
        /// Points with z &lt;= near plane or outside the valid distortion domain are rejected.
        /// </summary>
        public bool TryProjectCameraPoint(Vec3d pc, out double u, out double v)
        {
            u = v = 0;
            if (!(pc.Z >= NearPlaneMeters - 1e-9))
            {
                return false;
            }
            if (!TryDistortNormalized(pc.X / pc.Z, pc.Y / pc.Z, out double xd, out double yd))
            {
                return false;
            }
            u = Fx * xd + Cx;
            v = Fy * yd + Cy;
            ApplyImageRotation(ref u, ref v);
            return true;
        }

        public void ApplyImageRotation(ref double u, ref double v)
        {
            if (ImageRotation == 180)
            {
                u = Width - 1 - u;
                v = Height - 1 - v;
            }
        }

        /// <summary>Maps stream pixel (u right, v down) into Unity UI normalized coords via uv_rect.</summary>
        public static void MapToUvRect(double u, double v, int width, int height, double[] uvRect, out double xNorm, out double yNorm)
        {
            double rx = uvRect[0], ry = uvRect[1], rw = uvRect[2], rh = uvRect[3];
            xNorm = rx + (u / width) * rw;
            yNorm = ry + (1.0 - v / height) * rh;
        }

        /// <summary>
        /// Clips a camera-frame segment against the near plane z = NearPlaneMeters.
        /// Returns false when the whole segment lies behind the plane.
        /// </summary>
        public static bool ClipSegmentToNearPlane(ref Vec3d a, ref Vec3d b, double near = NearPlaneMeters)
        {
            bool aIn = a.Z >= near;
            bool bIn = b.Z >= near;
            if (aIn && bIn)
            {
                return true;
            }
            if (!aIn && !bIn)
            {
                return false;
            }
            double t = (near - a.Z) / (b.Z - a.Z);
            Vec3d p = Vec3d.Lerp(a, b, t);
            p.Z = near;
            if (aIn)
            {
                b = p;
            }
            else
            {
                a = p;
            }
            return true;
        }

        /// <summary>Liang-Barsky clipping of a 2D segment to [xmin,xmax] x [ymin,ymax].</summary>
        public static bool ClipSegment2D(
            ref double x0, ref double y0, ref double x1, ref double y1,
            double xmin, double ymin, double xmax, double ymax)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double t0 = 0, t1 = 1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { x0 - xmin, xmax - x0, y0 - ymin, ymax - y0 };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-15)
                {
                    if (q[i] < 0)
                    {
                        return false;
                    }
                    continue;
                }
                double r = q[i] / p[i];
                if (p[i] < 0)
                {
                    if (r > t1)
                    {
                        return false;
                    }
                    if (r > t0)
                    {
                        t0 = r;
                    }
                }
                else
                {
                    if (r < t0)
                    {
                        return false;
                    }
                    if (r < t1)
                    {
                        t1 = r;
                    }
                }
            }
            double nx0 = x0 + t0 * dx, ny0 = y0 + t0 * dy;
            double nx1 = x0 + t1 * dx, ny1 = y0 + t1 * dy;
            x0 = nx0;
            y0 = ny0;
            x1 = nx1;
            y1 = ny1;
            return true;
        }
    }
}
