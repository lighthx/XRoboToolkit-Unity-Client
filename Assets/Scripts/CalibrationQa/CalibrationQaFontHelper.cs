using System;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace XRoboToolkit.CalibrationQa
{
    /// <summary>
    /// Font safety helper ensuring zero tofu/square garbled glyphs on PICO OS.
    /// Built-in LegacyRuntime.ttf has no CJK glyphs; this helper attempts to load a
    /// verified dynamic OS CJK font when a GPU is available, and verifies glyph coverage
    /// per-string before rendering any Chinese copy, falling back cleanly to ASCII/EN.
    /// </summary>
    public static class CalibrationQaFontHelper
    {
        private static readonly string[] PreferredCjkOsFonts =
        {
            "Noto Sans CJK SC",
            "Noto Sans SC",
            "Source Han Sans SC",
            "PingFang SC",
            "Hiragino Sans GB",
            "Droid Sans Fallback",
            "Heiti SC",
            "STHeiti",
            "Roboto",
        };

        private const string CjkProbeSample = "标定热力图覆盖率左右腕头双目手眼完成";

        private static bool _initialized;
        private static Font _uiFont;
        private static bool _supportsCjk;

        public static Font GetUiFont()
        {
            EnsureInitialized();
            return _uiFont;
        }

        public static bool SupportsCjk
        {
            get
            {
                EnsureInitialized();
                return _supportsCjk;
            }
        }

        private static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }
            _initialized = true;

            Font fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _uiFont = fallback;
            _supportsCjk = false;

            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return;
            }

            try
            {
                Font osFont = Font.CreateDynamicFontFromOSFont(PreferredCjkOsFonts, 20);
                if (osFont != null && VerifyFontHasAllChars(osFont, CjkProbeSample) && VerifyFontHasAllChars(osFont, "ABC0123%"))
                {
                    _uiFont = osFont;
                    _supportsCjk = true;
                }
            }
            catch (Exception)
            {
                _uiFont = fallback;
                _supportsCjk = false;
            }
        }

        public static bool VerifyFontHasAllChars(Font font, string text)
        {
            if (font == null)
            {
                return false;
            }
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            try
            {
                font.RequestCharactersInTexture(text, 20, FontStyle.Normal);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c))
                    {
                        continue;
                    }
                    if (!font.HasCharacter(c))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Selects safe display text guaranteed never to produce missing-glyph tofu boxes.
        /// If preferredZh can be rendered completely by the active font, returns preferredZh;
        /// otherwise falls back to ASCII-sanitized fallbackEn, then asciiDefault.
        /// </summary>
        public static string SelectSafeText(
            Font font,
            bool fontSupportsCjk,
            string preferredZh,
            string fallbackEn,
            string asciiDefault)
        {
            if (fontSupportsCjk &&
                font != null &&
                !string.IsNullOrWhiteSpace(preferredZh) &&
                VerifyFontHasAllChars(font, preferredZh))
            {
                return preferredZh.Trim();
            }

            return SelectSafeAsciiFallback(fallbackEn, asciiDefault);
        }

        /// <summary>
        /// Pure testable overload using an explicit glyph-availability predicate.
        /// </summary>
        public static string SelectSafeText(
            Func<char, bool> hasGlyph,
            string preferredZh,
            string fallbackEn,
            string asciiDefault)
        {
            if (hasGlyph != null && !string.IsNullOrWhiteSpace(preferredZh))
            {
                string trimmedZh = preferredZh.Trim();
                bool allSupported = true;
                for (int i = 0; i < trimmedZh.Length; i++)
                {
                    char c = trimmedZh[i];
                    if (char.IsWhiteSpace(c))
                    {
                        continue;
                    }
                    if (!hasGlyph(c))
                    {
                        allSupported = false;
                        break;
                    }
                }
                if (allSupported)
                {
                    return trimmedZh;
                }
            }

            return SelectSafeAsciiFallback(fallbackEn, asciiDefault);
        }

        public static string SelectSafeText(string preferredZh, string fallbackEn, string asciiDefault)
        {
            EnsureInitialized();
            return SelectSafeText(_uiFont, _supportsCjk, preferredZh, fallbackEn, asciiDefault);
        }

        public static string SelectSafeAsciiFallback(string fallbackEn, string asciiDefault)
        {
            string safeEn = SanitizeToAscii(fallbackEn);
            if (!string.IsNullOrEmpty(safeEn))
            {
                return safeEn;
            }
            string safeDefault = SanitizeToAscii(asciiDefault);
            return string.IsNullOrEmpty(safeDefault) ? "QA ACTIVE" : safeDefault;
        }

        public static string SanitizeToAscii(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(raw.Length);
            bool lastWasSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c >= 0x20 && c <= 0x7E)
                {
                    sb.Append(c);
                    lastWasSpace = c == ' ';
                }
                else if (c == '\n' || c == '\r' || c == '\t')
                {
                    if (!lastWasSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else if (c == '·' || c == '•')
                {
                    sb.Append(" | ");
                    lastWasSpace = true;
                }
                else if (c == '—' || c == '–')
                {
                    sb.Append('-');
                    lastWasSpace = false;
                }
                else if (c == '×')
                {
                    sb.Append('x');
                    lastWasSpace = false;
                }
            }

            return sb.ToString().Trim();
        }

        public static bool IsAsciiPrintable(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n' || c == '\r' || c == '\t')
                {
                    continue;
                }
                if (c < 0x20 || c > 0x7E)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
