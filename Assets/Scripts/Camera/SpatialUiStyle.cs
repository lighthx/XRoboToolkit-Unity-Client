using UnityEngine;

/// <summary>
/// Procedural Modern Spatial UI style palette and 9-sliced rounded/pill/circle
/// sprites for floating multi-camera windows and the launcher bar.
/// </summary>
public static class SpatialUiStyle
{
    // Deep-space charcoal translucent card surface (#12161F @ 90% alpha).
    public static readonly Color CardBackgroundColor = new Color(0.071f, 0.086f, 0.122f, 0.94f);
    public static readonly Color HeaderBackgroundColor = new Color(0.094f, 0.118f, 0.169f, 0.96f);
    public static readonly Color LauncherBackgroundColor = new Color(0.071f, 0.086f, 0.122f, 0.90f);
    public static readonly Color VideoViewportBackgroundColor = new Color(0.020f, 0.027f, 0.043f, 1.0f);
    public static readonly Color NoSignalBackgroundColor = new Color(0.043f, 0.059f, 0.090f, 1.0f);
    public static readonly Color NoSignalTextColor = new Color(0.886f, 0.910f, 0.941f, 1.0f);

    public const int SharpBorderThicknessPx = 4;

    // Dynamic border states.
    public static readonly Color BorderIdleColor = new Color(0.24f, 0.30f, 0.40f, 0.55f);
    public static readonly Color BorderHoverColor = new Color(0.220f, 0.741f, 0.973f, 0.95f);  // #38BDF8
    public static readonly Color BorderLockedColor = new Color(0.961f, 0.620f, 0.043f, 0.95f); // #F59E0B

    // Bottom grab handle pill states.
    public static readonly Color HandleIdleColor = new Color(0.88f, 0.91f, 0.96f, 0.42f);
    public static readonly Color HandleActiveColor = new Color(0.220f, 0.741f, 0.973f, 0.95f); // #38BDF8
    public static readonly Color HandleLockedColor = new Color(0.961f, 0.620f, 0.043f, 0.40f); // #F59E0B muted

    // Camera identity accent colors.
    public static readonly Color LeftCameraColor = new Color(0.220f, 0.741f, 0.973f, 1f);  // #38BDF8 cyan-blue
    public static readonly Color HeadCameraColor = new Color(0.204f, 0.827f, 0.600f, 1f);  // #34D399 emerald
    public static readonly Color RightCameraColor = new Color(0.655f, 0.545f, 0.980f, 1f); // #A78BFA violet
    public static readonly Color DefaultCameraColor = new Color(0.580f, 0.639f, 0.722f, 1f);

    // Status indicator dot & text colors.
    public static readonly Color StatusPlayingDotColor = new Color(0.204f, 0.827f, 0.600f, 1f);  // #34D399
    public static readonly Color StatusWaitingDotColor = new Color(0.580f, 0.639f, 0.722f, 0.85f);
    public static readonly Color StatusNoSignalDotColor = new Color(0.973f, 0.443f, 0.443f, 1f); // #F87171
    public static readonly Color StatusStoppedDotColor = new Color(0.973f, 0.443f, 0.443f, 0.90f);
    public static readonly Color StatusPlayingTextColor = new Color(0.92f, 0.96f, 0.99f, 0.98f);
    public static readonly Color StatusWaitingTextColor = new Color(0.72f, 0.78f, 0.86f, 0.88f);

    // Header & launcher button colors.
    public static readonly Color ButtonNeutralColor = new Color(0.18f, 0.22f, 0.30f, 0.92f);
    public static readonly Color ButtonAccentColor = new Color(0.14f, 0.42f, 0.64f, 0.95f);
    public static readonly Color ButtonFollowActiveColor = new Color(0.055f, 0.647f, 0.914f, 0.95f); // #0EA5E9
    public static readonly Color ButtonLockActiveColor = new Color(0.85f, 0.53f, 0.04f, 0.96f);      // #F59E0B deep
    public static readonly Color ButtonSuccessColor = new Color(0.13f, 0.50f, 0.36f, 0.95f);
    public static readonly Color ButtonDangerColor = new Color(0.72f, 0.20f, 0.22f, 0.95f);

    private static Sprite _roundedRectSprite;
    private static Sprite _roundedBorderSprite;
    private static Sprite _sharpBorderSprite;
    private static Sprite _pillSprite;
    private static Sprite _circleSprite;

    public static Color GetCameraAccentColor(int port)
    {
        switch (port)
        {
            case MultiCameraPortUtility.LeftCameraPort:
                return LeftCameraColor;
            case MultiCameraPortUtility.HeadCameraPort:
                return HeadCameraColor;
            case MultiCameraPortUtility.RightCameraPort:
                return RightCameraColor;
            default:
                return DefaultCameraColor;
        }
    }

    public static Color WithAlpha(Color color, float alpha)
    {
        return new Color(color.r, color.g, color.b, alpha);
    }

    public static Sprite GetRoundedRectSprite()
    {
        if (_roundedRectSprite == null)
        {
            _roundedRectSprite = CreateRoundedRectSprite(64, 16, 0, "SpatialRoundedRect");
        }
        return _roundedRectSprite;
    }

    public static Sprite GetRoundedBorderSprite()
    {
        if (_roundedBorderSprite == null)
        {
            _roundedBorderSprite = CreateRoundedRectSprite(64, 16, 3, "SpatialRoundedBorder");
        }
        return _roundedBorderSprite;
    }

    /// <summary>
    /// Returns a pure 90-degree sharp-cornered 9-sliced hollow rectangle border sprite
    /// (zero corner radius, zero interior fill) for outward-only highlight strokes.
    /// </summary>
    public static Sprite GetSharpBorderSprite()
    {
        if (_sharpBorderSprite == null)
        {
            _sharpBorderSprite = CreateSharpRectBorderSprite(16, SharpBorderThicknessPx, "SpatialSharpBorder");
        }
        return _sharpBorderSprite;
    }

    public static Sprite GetPillSprite()
    {
        if (_pillSprite == null)
        {
            _pillSprite = CreateRoundedRectSprite(48, 22, 0, "SpatialPill");
        }
        return _pillSprite;
    }

    public static Sprite GetCircleSprite()
    {
        if (_circleSprite == null)
        {
            _circleSprite = CreateCircleSprite(32, "SpatialCircle");
        }
        return _circleSprite;
    }

    private static Sprite CreateRoundedRectSprite(int size, int radius, int borderThickness, string spriteName)
    {
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = spriteName;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.hideFlags = HideFlags.HideAndDontSave;

        Color32[] pixels = new Color32[size * size];
        float half = size * 0.5f;
        float innerHalf = half - radius;
        float r = Mathf.Max(1f, radius - 0.5f);

        for (int y = 0; y < size; y++)
        {
            float py = y + 0.5f - half;
            for (int x = 0; x < size; x++)
            {
                float px = x + 0.5f - half;
                float qx = Mathf.Abs(px) - innerHalf;
                float qy = Mathf.Abs(py) - innerHalf;
                float outsideDist = Mathf.Sqrt(
                    Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) +
                    Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                float insideDist = Mathf.Min(Mathf.Max(qx, qy), 0f);
                float sdf = outsideDist + insideDist - r;

                float outerAlpha = Mathf.Clamp01(0.5f - sdf);
                float alpha = outerAlpha;
                if (borderThickness > 0)
                {
                    float innerAlpha = Mathf.Clamp01(0.5f - (sdf + borderThickness));
                    alpha = Mathf.Clamp01(outerAlpha - innerAlpha);
                }

                byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, a);
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        Vector4 border = new Vector4(radius, radius, radius, radius);
        Sprite sprite = Sprite.Create(
            tex,
            new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f),
            100f,
            0u,
            SpriteMeshType.FullRect,
            border);
        sprite.name = spriteName;
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }

    private static Sprite CreateSharpRectBorderSprite(int size, int borderThickness, string spriteName)
    {
        int thickness = Mathf.Clamp(borderThickness, 1, size / 2);
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = spriteName;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Point;
        tex.hideFlags = HideFlags.HideAndDontSave;

        Color32[] pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            bool yEdge = y < thickness || y >= size - thickness;
            for (int x = 0; x < size; x++)
            {
                bool xEdge = x < thickness || x >= size - thickness;
                byte a = (xEdge || yEdge) ? (byte)255 : (byte)0;
                pixels[y * size + x] = new Color32(255, 255, 255, a);
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        Vector4 border = new Vector4(thickness, thickness, thickness, thickness);
        Sprite sprite = Sprite.Create(
            tex,
            new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f),
            100f,
            0u,
            SpriteMeshType.FullRect,
            border);
        sprite.name = spriteName;
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }

    private static Sprite CreateCircleSprite(int size, string spriteName)
    {
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = spriteName;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.hideFlags = HideFlags.HideAndDontSave;

        Color32[] pixels = new Color32[size * size];
        float center = size * 0.5f;
        float radius = center - 1f;

        for (int y = 0; y < size; y++)
        {
            float dy = y + 0.5f - center;
            for (int x = 0; x < size; x++)
            {
                float dx = x + 0.5f - center;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = Mathf.Clamp01(radius - dist + 0.5f);
                byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, a);
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        Sprite sprite = Sprite.Create(
            tex,
            new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f),
            100f);
        sprite.name = spriteName;
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
