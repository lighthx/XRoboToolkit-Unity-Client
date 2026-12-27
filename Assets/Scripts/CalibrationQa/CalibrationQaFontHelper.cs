using System;
using System.Text;
using System.Text.RegularExpressions;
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

        private const string CjkProbeSample = "未达标继续采集勿停止全部可结束标定角簇缺左上右下请把板推到对应覆盖率左右腕头双目手眼完成";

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
                if (osFont != null && VerifyFontHasAllChars(osFont, CjkProbeSample) && VerifyFontHasAllChars(osFont, "ABC0123%>=/()"))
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
        /// If preferredZh (after safe typographic punctuation adaptation for missing symbols like '≥')
        /// can be rendered completely by the active font, returns it;
        /// otherwise falls back to ASCII-sanitized fallbackEn, then asciiDefault.
        /// </summary>
        public static string SelectSafeText(
            Font font,
            bool fontSupportsCjk,
            string preferredZh,
            string fallbackEn,
            string asciiDefault)
        {
            if (fontSupportsCjk && font != null && !string.IsNullOrWhiteSpace(preferredZh))
            {
                string trimmedZh = preferredZh.Trim();
                if (VerifyFontHasAllChars(font, trimmedZh))
                {
                    return trimmedZh;
                }

                string adapted = AdaptMissingSymbolsForCjkFont(trimmedZh, c =>
                {
                    try
                    {
                        font.RequestCharactersInTexture(c.ToString(), 20, FontStyle.Normal);
                        return font.HasCharacter(c);
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                });
                if (!string.IsNullOrEmpty(adapted) && VerifyFontHasAllChars(font, adapted))
                {
                    return adapted;
                }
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
                if (HasAllChars(trimmedZh, hasGlyph))
                {
                    return trimmedZh;
                }

                string adapted = AdaptMissingSymbolsForCjkFont(trimmedZh, hasGlyph);
                if (!string.IsNullOrEmpty(adapted) && HasAllChars(adapted, hasGlyph))
                {
                    return adapted;
                }
            }

            return SelectSafeAsciiFallback(fallbackEn, asciiDefault);
        }

        public static string SelectSafeText(string preferredZh, string fallbackEn, string asciiDefault)
        {
            EnsureInitialized();
            return SelectSafeText(_uiFont, _supportsCjk, preferredZh, fallbackEn, asciiDefault);
        }

        private static bool HasAllChars(string text, Func<char, bool> hasGlyph)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    continue;
                }
                if (!hasGlyph(c))
                {
                    return false;
                }
            }
            return true;
        }

        private static string AdaptMissingSymbolsForCjkFont(string text, Func<char, bool> hasGlyph)
        {
            StringBuilder sb = new StringBuilder(text.Length + 8);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || hasGlyph(c))
                {
                    sb.Append(c);
                    continue;
                }
                switch (c)
                {
                    case '≥': sb.Append(">="); break;
                    case '≤': sb.Append("<="); break;
                    case '·':
                    case '•': sb.Append(" | "); break;
                    case '（': sb.Append('('); break;
                    case '）': sb.Append(')'); break;
                    case '，': sb.Append(", "); break;
                    case '：': sb.Append(": "); break;
                    case '、': sb.Append('/'); break;
                    case '—':
                    case '–': sb.Append('-'); break;
                    case '×': sb.Append('x'); break;
                    default:
                        return string.Empty;
                }
            }
            return sb.ToString().Trim();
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

            StringBuilder sb = new StringBuilder(raw.Length + 8);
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
                else if (c == '≥')
                {
                    sb.Append(">=");
                    lastWasSpace = false;
                }
                else if (c == '≤')
                {
                    sb.Append("<=");
                    lastWasSpace = false;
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
                else if (c == '（')
                {
                    sb.Append('(');
                    lastWasSpace = false;
                }
                else if (c == '）')
                {
                    sb.Append(')');
                    lastWasSpace = false;
                }
                else if (c == '，')
                {
                    sb.Append(", ");
                    lastWasSpace = true;
                }
                else if (c == '：')
                {
                    sb.Append(": ");
                    lastWasSpace = true;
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

    /// <summary>
    /// Formats plain, operator-friendly Chinese (and font-safe English fallback) copy for
    /// live calibration hard-gate warnings, guaranteeing zero leaked internal schema keys
    /// (such as left_wrist, missing_corners, ready_coverage, corners_ok, all_ready, etc.).
    /// </summary>
    public static class CalibrationQaCopyFormatter
    {
        public const string NotReadyHeadlineZh = "未达标·继续采集（勿停止）";
        public const string NotReadyHeadlineEn = "NOT READY - KEEP COLLECTING (DO NOT STOP)";
        public const string AllReadyHeadlineZh = "全部达标·可结束标定";
        public const string AllReadyHeadlineEn = "ALL READY - CAN FINALIZE";
        public const string FailedHeadlineZh = "标定未通过·请重新采集";
        public const string FailedHeadlineEn = "CALIBRATION FAILED - RECOLLECT";
        public const string AbortedHeadlineZh = "标定已中止";
        public const string AbortedHeadlineEn = "CALIBRATION ABORTED";

        private static readonly string[] ForbiddenInternalKeys =
        {
            "head_left",
            "head_right",
            "left_wrist",
            "right_wrist",
            "missing_corners",
            "ready_coverage",
            "ready_threshold",
            "corners_ok",
            "all_ready",
            "ready_to_finalize",
            "coverage_ratio",
            "coverage_cells",
            "cell_target_count",
            "stereo:head",
            "handeye_pair:left_wrist_to_right_wrist",
            "handeye_pair",
            "intrinsic:",
            "handeye:left",
            "handeye:right",
            "calib_live_qa_v1",
            "distortion_model",
            "stream_port",
            "video_channel",
            "advice_code",
            "top_left",
            "top_right",
            "bottom_left",
            "bottom_right",
        };

        private static readonly (string Key, string Zh, string En)[] KeyReplacements =
        {
            ("handeye_pair:left_wrist_to_right_wrist", "双腕协同", "dual-wrist"),
            ("intrinsic:head_left", "头部左目", "Head Left"),
            ("intrinsic:head_right", "头部右目", "Head Right"),
            ("intrinsic:left_wrist", "左腕相机", "Left Wrist"),
            ("intrinsic:right_wrist", "右腕相机", "Right Wrist"),
            ("stereo:head", "头部双目", "Head Stereo"),
            ("handeye:left", "左臂手眼", "Left Hand-Eye"),
            ("handeye:right", "右臂手眼", "Right Hand-Eye"),
            ("head_left", "头部左目", "Head Left"),
            ("head_right", "头部右目", "Head Right"),
            ("left_wrist", "左腕相机", "Left Wrist"),
            ("right_wrist", "右腕相机", "Right Wrist"),
            ("top_left", "左上角", "top-left"),
            ("top_right", "右上角", "top-right"),
            ("bottom_left", "左下角", "bottom-left"),
            ("bottom_right", "右下角", "bottom-right"),
            ("missing_corners", "缺失角落", "missing corners"),
            ("ready_coverage", "达标覆盖率", "target coverage"),
            ("ready_threshold", "达标覆盖率", "target coverage"),
            ("corners_ok", "四角覆盖", "corner coverage"),
            ("all_ready", "全部达标", "all ready"),
            ("ready_to_finalize", "可结束标定", "ready to finalize"),
            ("coverage_ratio", "覆盖率", "coverage"),
            ("coverage_cells", "覆盖网格", "coverage grid"),
            ("cell_target_count", "单格采样数", "cell samples"),
            ("handeye_pair", "双腕协同", "dual-wrist"),
            ("intrinsic:", "单目", "camera "),
            ("calib_live_qa_v1", "标定监测", "calibration QA"),
            ("distortion_model", "镜头模型", "lens model"),
            ("stream_port", "视频通道", "video stream"),
            ("video_channel", "视频通道", "video stream"),
            ("advice_code", "提示", "tip"),
        };

        public static bool ContainsInternalKeyLeak(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            string lower = text.ToLowerInvariant();
            for (int i = 0; i < ForbiddenInternalKeys.Length; i++)
            {
                if (lower.Contains(ForbiddenInternalKeys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static string SanitizeOperatorText(string raw, bool preferZh)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string result = raw.Trim();
            for (int i = 0; i < KeyReplacements.Length; i++)
            {
                string key = KeyReplacements[i].Key;
                string rep = preferZh ? KeyReplacements[i].Zh : KeyReplacements[i].En;
                result = Regex.Replace(result, Regex.Escape(key), rep, RegexOptions.IgnoreCase);
            }

            return Regex.Replace(result, @"\s{2,}", " ").Trim();
        }

        public static string FriendlyCameraNameZh(string cameraId, string serverLabelZh = null)
        {
            if (!string.IsNullOrWhiteSpace(serverLabelZh))
            {
                string sanitized = SanitizeOperatorText(serverLabelZh, preferZh: true);
                if (!string.IsNullOrEmpty(sanitized))
                {
                    return sanitized;
                }
            }
            switch ((cameraId ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "head_left": return "头部左目";
                case "head_right": return "头部右目";
                case "left_wrist": return "左腕相机";
                case "right_wrist": return "右腕相机";
                default: return "相机";
            }
        }

        public static string FriendlyCameraNameEn(string cameraId, string serverLabelEn = null, string fallbackEn = null)
        {
            if (!string.IsNullOrWhiteSpace(serverLabelEn))
            {
                string sanitized = SanitizeOperatorText(serverLabelEn, preferZh: false);
                if (!string.IsNullOrEmpty(sanitized))
                {
                    return sanitized;
                }
            }
            if (!string.IsNullOrWhiteSpace(fallbackEn))
            {
                string sanitized = SanitizeOperatorText(fallbackEn, preferZh: false);
                if (!string.IsNullOrEmpty(sanitized))
                {
                    return sanitized;
                }
            }
            switch ((cameraId ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "head_left": return "Head Left";
                case "head_right": return "Head Right";
                case "left_wrist": return "Left Wrist";
                case "right_wrist": return "Right Wrist";
                default: return "Camera";
            }
        }

        public static string FormatGateHeadlineZh(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return NotReadyHeadlineZh;
            }
            if (string.Equals(summary.State, "failed", StringComparison.OrdinalIgnoreCase))
            {
                return FailedHeadlineZh;
            }
            if (string.Equals(summary.State, "aborted", StringComparison.OrdinalIgnoreCase))
            {
                return AbortedHeadlineZh;
            }
            if (string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase) || summary.IsAllReady)
            {
                return AllReadyHeadlineZh;
            }
            return NotReadyHeadlineZh;
        }

        public static string FormatGateHeadlineEn(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return NotReadyHeadlineEn;
            }
            if (string.Equals(summary.State, "failed", StringComparison.OrdinalIgnoreCase))
            {
                return FailedHeadlineEn;
            }
            if (string.Equals(summary.State, "aborted", StringComparison.OrdinalIgnoreCase))
            {
                return AbortedHeadlineEn;
            }
            if (string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase) || summary.IsAllReady)
            {
                return AllReadyHeadlineEn;
            }
            return NotReadyHeadlineEn;
        }

        public static string FormatCameraProgressZh(QaCameraCoverage cam)
        {
            if (cam == null)
            {
                return "等待相机数据";
            }

            int curPct = Mathf.RoundToInt(Mathf.Clamp01(cam.CoverageRatio) * 100f);
            int reqPct = Mathf.RoundToInt(Mathf.Clamp01(cam.ReadyCoverage) * 100f);
            int coveredCorners = cam.CoveredCornerCount;

            if (cam.IsReady)
            {
                return $"已达标 {curPct}% / ≥{reqPct}% · 角簇 4/4";
            }

            string missingZh = QaCornerClusters.FormatMissingListZh(cam.MissingCornerMask);
            if (!string.IsNullOrEmpty(missingZh))
            {
                return $"当前 {curPct}% / 需 ≥{reqPct}% · 角簇 {coveredCorners}/4，缺{missingZh}";
            }
            if (!cam.CornersOk)
            {
                return $"当前 {curPct}% / 需 ≥{reqPct}% · 角簇未达标({coveredCorners}/4)";
            }
            return $"当前 {curPct}% / 需 ≥{reqPct}% · 角簇 {coveredCorners}/4";
        }

        public static string FormatCameraProgressEn(QaCameraCoverage cam)
        {
            if (cam == null)
            {
                return "No camera data";
            }

            int curPct = Mathf.RoundToInt(Mathf.Clamp01(cam.CoverageRatio) * 100f);
            int reqPct = Mathf.RoundToInt(Mathf.Clamp01(cam.ReadyCoverage) * 100f);
            int coveredCorners = cam.CoveredCornerCount;

            if (cam.IsReady)
            {
                return $"READY {curPct}% / >={reqPct}% | Corners 4/4";
            }

            string missingEn = QaCornerClusters.FormatMissingListEn(cam.MissingCornerMask);
            if (!string.IsNullOrEmpty(missingEn))
            {
                return $"{curPct}% / >={reqPct}% | Corners {coveredCorners}/4 (Missing {missingEn})";
            }
            if (!cam.CornersOk)
            {
                return $"{curPct}% / >={reqPct}% | Corners {coveredCorners}/4 (Incomplete)";
            }
            return $"{curPct}% / >={reqPct}% | Corners {coveredCorners}/4";
        }

        public static string FormatGateDetailZh(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return "等待标定数据...";
            }
            if (string.Equals(summary.State, "failed", StringComparison.OrdinalIgnoreCase))
            {
                return "标定求解未通过，请重新全面采集后重试";
            }
            if (string.Equals(summary.State, "aborted", StringComparison.OrdinalIgnoreCase))
            {
                return "本次标定已中止";
            }
            if (string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase) || summary.IsAllReady)
            {
                return "全部相机覆盖率与 4/4 角簇已达标，可结束标定";
            }

            QaCameraCoverage worst = summary.FindMostLaggingCamera();
            if (worst != null)
            {
                string camName = FriendlyCameraNameZh(worst.CameraId, worst.LabelZh);
                return $"{camName}：{FormatCameraProgressZh(worst)}";
            }

            return $"已达标 {summary.ReadyCameraCount}/{Mathf.Max(1, summary.Cameras.Count)} 路，请继续采集直到全部达标";
        }

        public static string FormatGateDetailEn(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return "Waiting for calibration telemetry...";
            }
            if (string.Equals(summary.State, "failed", StringComparison.OrdinalIgnoreCase))
            {
                return "Calibration failed. Recollect full coverage and retry.";
            }
            if (string.Equals(summary.State, "aborted", StringComparison.OrdinalIgnoreCase))
            {
                return "Calibration aborted.";
            }
            if (string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase) || summary.IsAllReady)
            {
                return "All cameras met coverage and 4/4 corner targets. Ready to finalize.";
            }

            QaCameraCoverage worst = summary.FindMostLaggingCamera();
            if (worst != null)
            {
                string camName = FriendlyCameraNameEn(worst.CameraId, worst.LabelEn);
                return $"{camName}: {FormatCameraProgressEn(worst)}";
            }

            return $"{summary.ReadyCameraCount}/{Mathf.Max(1, summary.Cameras.Count)} cameras ready - keep collecting until all targets pass";
        }

        private static readonly string[] NegatedReadyPhrases =
        {
            "尚未全部达标",
            "未全部达标",
            "尚未达标",
            "未达标",
            "尚未完成",
            "未完成",
            "切勿提前停止",
            "切勿停止",
            "请勿停止",
            "不要停止",
            "勿停止",
            "不可结束",
            "不要结束",
            "请勿结束",
            "勿结束",
            "不可提交",
            "不要提交",
            "not ready",
            "do not stop",
            "don't stop",
            "cannot finalize",
            "can't finalize",
            "not finished",
            "not complete",
            "incomplete",
        };

        private static readonly string[] PositiveFinishOrReadyPhrases =
        {
            "可结束",
            "可以结束",
            "结束标定",
            "可停止",
            "可以停止",
            "停止采集",
            "已完成",
            "采集完成",
            "采样完成",
            "标定完成",
            "可提交",
            "可以提交",
            "全部达标",
            "均已达标",
            "已全部达标",
            "全部就绪",
            "已经达标",
            "已达标",
            "可以完成",
            "可完成",
            "ready to finalize",
            "can finalize",
            "safe to finish",
            "safe to stop",
            "you can stop",
            "can stop",
            "all ready",
            "all targets ready",
            "all cameras ready",
            "finish recording",
            "coverage ready",
            "calibration ready",
            "ready to submit",
            "ready to solve",
            "finished",
            "completed",
            "complete",
        };

        public static bool ContainsContradictoryReadyOrFinishCopy(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string normalized = text.Trim().ToLowerInvariant();
            for (int i = 0; i < NegatedReadyPhrases.Length; i++)
            {
                normalized = normalized.Replace(NegatedReadyPhrases[i], " ");
            }
            for (int i = 0; i < PositiveFinishOrReadyPhrases.Length; i++)
            {
                if (normalized.Contains(PositiveFinishOrReadyPhrases[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static string FormatSummaryAdviceZh(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return "等待标定数据...";
            }

            string backendZh = SanitizeOperatorText(summary.SummaryAdviceZh, preferZh: true);

            if (summary.IsAllReady || string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrEmpty(backendZh) ? backendZh : AllReadyHeadlineZh;
            }

            if (summary.IsTerminalState)
            {
                return !string.IsNullOrEmpty(backendZh) ? backendZh : FormatGateDetailZh(summary);
            }

            // Structural guard: whenever server claims ready_to_finalize/all_ready while PICO hard gate
            // determines IsAllReady == false, unconditionally drop backend advice; also filter contradictory phrases.
            bool serverClaimedReady = !summary.IsAllReady && (summary.ReadyToFinalize || summary.AllReady);
            if (serverClaimedReady || ContainsContradictoryReadyOrFinishCopy(backendZh))
            {
                backendZh = string.Empty;
            }

            QaCameraCoverage worst = summary.FindMostLaggingCamera();
            string cornerPrompt = string.Empty;
            string gapPrompt = string.Empty;
            if (worst != null)
            {
                string camName = FriendlyCameraNameZh(worst.CameraId, worst.LabelZh);
                int curPct = Mathf.RoundToInt(Mathf.Clamp01(worst.CoverageRatio) * 100f);
                int reqPct = Mathf.RoundToInt(Mathf.Clamp01(worst.ReadyCoverage) * 100f);
                if (!worst.HasCoverageMet)
                {
                    gapPrompt = $"{camName}当前 {curPct}% / 需 ≥{reqPct}%";
                }
                string missingZh = QaCornerClusters.FormatMissingListZh(worst.MissingCornerMask);
                if (!string.IsNullOrEmpty(missingZh))
                {
                    cornerPrompt = $"缺{missingZh}角，请把标定板推到对应角落";
                }
                else if (!worst.CornersOk)
                {
                    cornerPrompt = "四角未覆盖完整，请把标定板推到画面四角";
                }
            }

            if (!string.IsNullOrEmpty(backendZh))
            {
                StringBuilder sb = new StringBuilder(backendZh);
                bool hasCornerHint = !string.IsNullOrEmpty(cornerPrompt) && !backendZh.Contains("缺");
                bool hasGapHint = !string.IsNullOrEmpty(gapPrompt) && !backendZh.Contains("%");
                if (hasGapHint || hasCornerHint)
                {
                    sb.Append("（");
                    if (hasGapHint)
                    {
                        sb.Append(gapPrompt);
                    }
                    if (hasGapHint && hasCornerHint)
                    {
                        sb.Append("，");
                    }
                    if (hasCornerHint)
                    {
                        sb.Append(cornerPrompt);
                    }
                    sb.Append("）");
                }
                return sb.ToString();
            }

            if (!string.IsNullOrEmpty(gapPrompt) && !string.IsNullOrEmpty(cornerPrompt))
            {
                return $"{gapPrompt}，{cornerPrompt}";
            }
            if (!string.IsNullOrEmpty(cornerPrompt))
            {
                return cornerPrompt;
            }
            if (!string.IsNullOrEmpty(gapPrompt))
            {
                return $"{gapPrompt}，请继续移动标定板补拍未覆盖区域";
            }
            return "尚未全部达标，请继续采集，切勿提前停止";
        }

        public static string FormatSummaryAdviceEn(CalibrationQaSummary summary)
        {
            if (summary == null)
            {
                return "Waiting for calibration telemetry...";
            }

            string backendEn = SanitizeOperatorText(summary.SummaryAdviceEn, preferZh: false);

            if (summary.IsAllReady || string.Equals(summary.State, "succeeded", StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrEmpty(backendEn) ? backendEn : AllReadyHeadlineEn;
            }

            if (summary.IsTerminalState)
            {
                return !string.IsNullOrEmpty(backendEn) ? backendEn : FormatGateDetailEn(summary);
            }

            // Structural guard: whenever server claims ready_to_finalize/all_ready while PICO hard gate
            // determines IsAllReady == false, unconditionally drop backend advice; also filter contradictory phrases.
            bool serverClaimedReady = !summary.IsAllReady && (summary.ReadyToFinalize || summary.AllReady);
            if (serverClaimedReady || ContainsContradictoryReadyOrFinishCopy(backendEn))
            {
                backendEn = string.Empty;
            }

            QaCameraCoverage worst = summary.FindMostLaggingCamera();
            string extra = worst != null ? FormatCameraProgressEn(worst) : string.Empty;
            if (!string.IsNullOrEmpty(backendEn))
            {
                if (!string.IsNullOrEmpty(extra) && !backendEn.Contains("%"))
                {
                    return $"{backendEn} ({extra})";
                }
                return backendEn;
            }

            if (worst != null)
            {
                string camName = FriendlyCameraNameEn(worst.CameraId, worst.LabelEn);
                string missingEn = QaCornerClusters.FormatMissingListEn(worst.MissingCornerMask);
                if (!string.IsNullOrEmpty(missingEn))
                {
                    return $"{camName} {extra} - push board to {missingEn} corners";
                }
                return $"{camName} {extra} - keep moving board across missing cells";
            }

            return "Not ready yet - keep collecting (do not stop)";
        }

        public static string FormatTileFootnoteZh(QaCameraCoverage cam)
        {
            if (cam == null)
            {
                return "暂无相机数据";
            }
            return FormatCameraProgressZh(cam);
        }

        public static string FormatTileFootnoteEn(QaCameraCoverage cam)
        {
            if (cam == null)
            {
                return "No camera data";
            }
            return FormatCameraProgressEn(cam);
        }
    }
}
