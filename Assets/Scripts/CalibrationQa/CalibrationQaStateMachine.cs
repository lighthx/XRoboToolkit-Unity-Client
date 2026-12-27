using System;
using System.Collections.Generic;
using System.Net;
using UnityEngine;

namespace XRoboToolkit.CalibrationQa
{
    public enum QaVisibilityPhase
    {
        HiddenIdle = 0,
        ActiveVisible = 1,
        ActiveUserHidden = 2,
        TerminalHoldVisible = 3,
        TerminalUserHidden = 4,
    }

    public struct CalibrationQaEndpointInputs
    {
        public string ManualHostOverride;
        public string IntentQaSummaryUrl;
        public string ActiveVideoPeerAddress;
        public string ActiveAudioHost;
        public string VisionStoreAddress;
        public string TcpTargetIp;
        public string PcServiceAddress;
    }

    public struct ResolvedQaEndpoint
    {
        public string Url;
        public string DisplayHost;
        public string Source;
        public bool IsValid => !string.IsNullOrEmpty(Url);
    }

    /// <summary>
    /// Resolves the HTTP endpoint for GET http://&lt;robot-ip&gt;:18888/api/qa-summary.
    /// Explicit overrides (overview card host override, Android intent extra qa_summary_url)
    /// take precedence for relay-host setups; otherwise auto-discovery follows the strict
    /// priority excluding empty and loopback addresses (127.0.0.1 / localhost / ::1 / 0.0.0.0):
    ///   1) active RemoteCameraWindow.VideoPeerAddress
    ///   2) UICameraCtrl.ActiveAudioHost
    ///   3) RemoteVisionAddressStore.Load(lastVideoSource)
    ///   4) TcpHandler.GetTargetIP -> PcServiceAddressStore.Load()
    /// </summary>
    public static class CalibrationQaEndpointResolver
    {
        public const int DefaultQaPort = 18888;
        public const string DefaultQaPath = "/api/qa-summary";
        public const string IntentExtraKey = "qa_summary_url";
        public const string ConfigFileName = "qa_summary_url.txt";
        public const string HostOverridePrefKey = "CalibrationQa.HostOverride";

        public static string LoadHostOverride()
        {
            return PlayerPrefs.HasKey(HostOverridePrefKey)
                ? PlayerPrefs.GetString(HostOverridePrefKey, string.Empty).Trim()
                : string.Empty;
        }

        public static bool TrySaveHostOverride(string rawInput, out string normalizedDisplay)
        {
            normalizedDisplay = string.Empty;
            if (string.IsNullOrWhiteSpace(rawInput))
            {
                ClearHostOverride();
                return true;
            }

            if (!TryBuildEndpointUrl(rawInput, allowLoopback: true, out _, out normalizedDisplay))
            {
                return false;
            }

            PlayerPrefs.SetString(HostOverridePrefKey, rawInput.Trim());
            PlayerPrefs.Save();
            return true;
        }

        public static void ClearHostOverride()
        {
            if (PlayerPrefs.HasKey(HostOverridePrefKey))
            {
                PlayerPrefs.DeleteKey(HostOverridePrefKey);
                PlayerPrefs.Save();
            }
        }

        public static ResolvedQaEndpoint Resolve(in CalibrationQaEndpointInputs inputs)
        {
            if (TryBuildEndpointUrl(inputs.ManualHostOverride, allowLoopback: true, out string overrideUrl, out string overrideHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = overrideUrl,
                    DisplayHost = overrideHost,
                    Source = "override",
                };
            }

            if (TryBuildEndpointUrl(inputs.IntentQaSummaryUrl, allowLoopback: true, out string intentUrl, out string intentHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = intentUrl,
                    DisplayHost = intentHost,
                    Source = "intent",
                };
            }

            if (TryBuildEndpointUrl(inputs.ActiveVideoPeerAddress, allowLoopback: false, out string peerUrl, out string peerHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = peerUrl,
                    DisplayHost = peerHost,
                    Source = "video_peer",
                };
            }

            if (TryBuildEndpointUrl(inputs.ActiveAudioHost, allowLoopback: false, out string audioUrl, out string audioHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = audioUrl,
                    DisplayHost = audioHost,
                    Source = "audio_host",
                };
            }

            if (TryBuildEndpointUrl(inputs.VisionStoreAddress, allowLoopback: false, out string visionUrl, out string visionHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = visionUrl,
                    DisplayHost = visionHost,
                    Source = "vision_store",
                };
            }

            if (TryBuildEndpointUrl(inputs.TcpTargetIp, allowLoopback: false, out string tcpUrl, out string tcpHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = tcpUrl,
                    DisplayHost = tcpHost,
                    Source = "tcp_target",
                };
            }

            if (TryBuildEndpointUrl(inputs.PcServiceAddress, allowLoopback: false, out string pcUrl, out string pcHost))
            {
                return new ResolvedQaEndpoint
                {
                    Url = pcUrl,
                    DisplayHost = pcHost,
                    Source = "pc_store",
                };
            }

            return new ResolvedQaEndpoint
            {
                Url = string.Empty,
                DisplayHost = string.Empty,
                Source = "none",
            };
        }

        /// <summary>
        /// Collects distinct valid non-loopback candidate hosts from auto-discovery inputs
        /// so the overview card can let the operator cycle hosts without typing.
        /// </summary>
        public static List<string> CollectAutoCandidates(in CalibrationQaEndpointInputs inputs)
        {
            List<string> results = new List<string>();
            AddCandidateIfValid(results, inputs.ActiveVideoPeerAddress);
            AddCandidateIfValid(results, inputs.ActiveAudioHost);
            AddCandidateIfValid(results, inputs.VisionStoreAddress);
            AddCandidateIfValid(results, inputs.TcpTargetIp);
            AddCandidateIfValid(results, inputs.PcServiceAddress);
            return results;
        }

        private static void AddCandidateIfValid(List<string> list, string raw)
        {
            if (!TryBuildEndpointUrl(raw, allowLoopback: false, out _, out string displayHost))
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], displayHost, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            list.Add(displayHost);
        }

        public static bool TryBuildEndpointUrl(
            string raw,
            bool allowLoopback,
            out string url,
            out string displayHost)
        {
            url = string.Empty;
            displayHost = string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();

            // Full URL form: http://host[:port][/path] or https://...
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri) ||
                    string.IsNullOrWhiteSpace(uri.Host))
                {
                    return false;
                }
                if (!allowLoopback && IsExcludedAutoHost(uri.Host))
                {
                    return false;
                }

                string path = string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/"
                    ? DefaultQaPath
                    : uri.AbsolutePath;
                int port = uri.IsDefaultPort && !HasExplicitPort(trimmed)
                    ? DefaultQaPort
                    : uri.Port;
                UriBuilder builder = new UriBuilder(uri.Scheme, uri.Host, port, path);
                if (!string.IsNullOrEmpty(uri.Query))
                {
                    builder.Query = uri.Query.TrimStart('?');
                }
                url = builder.Uri.AbsoluteUri;
                displayHost = port == DefaultQaPort ? uri.Host : $"{uri.Host}:{port}";
                return true;
            }

            // Bare IPv6 address (e.g. fe80::1 or 2001:db8::1)
            if (IPAddress.TryParse(trimmed, out IPAddress parsedIp))
            {
                if (!allowLoopback && IsExcludedAutoIp(parsedIp))
                {
                    return false;
                }
                string canonical = parsedIp.ToString();
                if (parsedIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                {
                    url = $"http://[{canonical}]:{DefaultQaPort}{DefaultQaPath}";
                    displayHost = canonical;
                }
                else
                {
                    url = $"http://{canonical}:{DefaultQaPort}{DefaultQaPath}";
                    displayHost = canonical;
                }
                return true;
            }

            // host[:port] or [ipv6]:port
            if (Uri.TryCreate($"http://{trimmed}", UriKind.Absolute, out Uri hostUri) &&
                !string.IsNullOrWhiteSpace(hostUri.Host))
            {
                if (!allowLoopback && IsExcludedAutoHost(hostUri.Host))
                {
                    return false;
                }
                int port = HasExplicitPort($"http://{trimmed}") ? hostUri.Port : DefaultQaPort;
                string path = string.IsNullOrEmpty(hostUri.AbsolutePath) || hostUri.AbsolutePath == "/"
                    ? DefaultQaPath
                    : hostUri.AbsolutePath;
                UriBuilder builder = new UriBuilder("http", hostUri.Host, port, path);
                url = builder.Uri.AbsoluteUri;
                displayHost = port == DefaultQaPort ? hostUri.Host : $"{hostUri.Host}:{port}";
                return true;
            }

            return false;
        }

        private static bool HasExplicitPort(string urlWithScheme)
        {
            int schemeEnd = urlWithScheme.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0)
            {
                return false;
            }
            int authorityStart = schemeEnd + 3;
            int pathStart = urlWithScheme.IndexOf('/', authorityStart);
            string authority = pathStart >= 0
                ? urlWithScheme.Substring(authorityStart, pathStart - authorityStart)
                : urlWithScheme.Substring(authorityStart);

            int bracketClose = authority.LastIndexOf(']');
            int colon = authority.LastIndexOf(':');
            return colon > bracketClose && colon < authority.Length - 1;
        }

        public static bool IsExcludedAutoHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return true;
            }
            string clean = host.Trim().Trim('[', ']');
            if (string.Equals(clean, "localhost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "0.0.0.0", StringComparison.Ordinal))
            {
                return true;
            }
            if (IPAddress.TryParse(clean, out IPAddress ip))
            {
                return IsExcludedAutoIp(ip);
            }
            return false;
        }

        private static bool IsExcludedAutoIp(IPAddress ip)
        {
            if (ip == null)
            {
                return true;
            }
            if (IPAddress.IsLoopback(ip) ||
                ip.Equals(IPAddress.Any) ||
                ip.Equals(IPAddress.IPv6Any) ||
                ip.IsIPv6Multicast)
            {
                return true;
            }
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] bytes = ip.GetAddressBytes();
                if (bytes[0] == 0 || bytes[0] == 127 || bytes[0] >= 224)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public struct QaStateUpdateResult
    {
        public bool DataChanged;
        public bool VisibilityChanged;
        public bool DroppedOutOfOrderSeq;
        public bool ClearedByStaleTimeout;
        public bool CollapsedAfterTerminalHold;
    }

    /// <summary>
    /// Deterministic state machine controlling live calibration QA auto-visibility,
    /// ETag/304 liveness tracking, seq deduplication/ordering, stale timeout clearing,
    /// terminal result hold (~6s), manual QA OFF suppression + new-session auto-restore,
    /// and polling backoff intervals.
    /// </summary>
    public sealed class CalibrationQaStateMachine
    {
        public const float ActivePollIntervalSeconds = 0.6f;     // ~1.67 Hz (within 1-2 Hz)
        public const float TerminalHoldPollIntervalSeconds = 1.0f;
        public const float IdleProbeIntervalSeconds = 5.0f;
        public const float TerminalHoldSeconds = 6.0f;

        private static readonly float[] ActiveFailureBackoffSeconds = { 1.0f, 2.0f, 5.0f };
        private static readonly float[] IdleFailureBackoffSeconds = { 5.0f, 8.0f, 10.0f };

        public QaVisibilityPhase Phase { get; private set; } = QaVisibilityPhase.HiddenIdle;
        public CalibrationQaSummary CurrentSummary { get; private set; }
        public string CurrentSessionId { get; private set; } = string.Empty;
        public long CurrentSeq { get; private set; } = -1;
        public string LastEtag { get; private set; } = string.Empty;
        public float LastValidContactRealtime { get; private set; } = -1f;
        public int ConsecutiveFailures { get; private set; }
        public bool UserEnabled { get; private set; } = true;
        public string LastTransitionReason { get; private set; } = "init";

        private float _terminalEnteredRealtime = -1f;
        private string _activeTerminalKey = string.Empty;
        private string _dismissedTerminalKey = string.Empty;
        private string _suppressedSessionId;

        public bool ShouldShowHeatmaps => Phase == QaVisibilityPhase.ActiveVisible && CurrentSummary != null;
        public bool ShouldShowOverview =>
            (Phase == QaVisibilityPhase.ActiveVisible || Phase == QaVisibilityPhase.TerminalHoldVisible) &&
            CurrentSummary != null;
        public bool ShouldShowAnyUi => ShouldShowHeatmaps || ShouldShowOverview;

        public void Reset()
        {
            Phase = QaVisibilityPhase.HiddenIdle;
            CurrentSummary = null;
            CurrentSessionId = string.Empty;
            CurrentSeq = -1;
            LastEtag = string.Empty;
            LastValidContactRealtime = -1f;
            ConsecutiveFailures = 0;
            _terminalEnteredRealtime = -1f;
            _activeTerminalKey = string.Empty;
            _dismissedTerminalKey = string.Empty;
            _suppressedSessionId = null;
            LastTransitionReason = "reset";
        }

        /// <summary>
        /// Clears ETag / cached endpoint state when switching target host, without erasing user toggle.
        /// </summary>
        public QaStateUpdateResult OnEndpointChanged()
        {
            bool hadUi = ShouldShowAnyUi;
            bool hadSummary = CurrentSummary != null;
            Phase = QaVisibilityPhase.HiddenIdle;
            CurrentSummary = null;
            CurrentSessionId = string.Empty;
            CurrentSeq = -1;
            LastEtag = string.Empty;
            LastValidContactRealtime = -1f;
            ConsecutiveFailures = 0;
            _terminalEnteredRealtime = -1f;
            _activeTerminalKey = string.Empty;
            _dismissedTerminalKey = string.Empty;
            LastTransitionReason = "endpoint_changed";
            return new QaStateUpdateResult
            {
                DataChanged = hadSummary,
                VisibilityChanged = hadUi,
            };
        }

        public QaStateUpdateResult SetUserEnabled(bool enabled)
        {
            QaStateUpdateResult result = default;
            if (UserEnabled == enabled)
            {
                return result;
            }

            bool prevHeat = ShouldShowHeatmaps;
            bool prevOverview = ShouldShowOverview;

            UserEnabled = enabled;
            if (!enabled)
            {
                // Record the session active when the user manually pressed QA OFF so a
                // brand-new session_id can auto-restore visibility later.
                _suppressedSessionId = CurrentSessionId;
                if (Phase == QaVisibilityPhase.ActiveVisible)
                {
                    Phase = QaVisibilityPhase.ActiveUserHidden;
                    LastTransitionReason = "user_hidden_active";
                }
                else if (Phase == QaVisibilityPhase.TerminalHoldVisible)
                {
                    Phase = QaVisibilityPhase.TerminalUserHidden;
                    LastTransitionReason = "user_hidden_terminal";
                }
            }
            else
            {
                _suppressedSessionId = null;
                if (Phase == QaVisibilityPhase.ActiveUserHidden && CurrentSummary != null)
                {
                    Phase = QaVisibilityPhase.ActiveVisible;
                    LastTransitionReason = "user_restored_active";
                }
                else if (Phase == QaVisibilityPhase.TerminalUserHidden && CurrentSummary != null)
                {
                    Phase = QaVisibilityPhase.TerminalHoldVisible;
                    LastTransitionReason = "user_restored_terminal";
                }
            }

            result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
            return result;
        }

        public QaStateUpdateResult ToggleUserEnabled()
        {
            return SetUserEnabled(!UserEnabled);
        }

        public QaStateUpdateResult ApplyHttp200(
            CalibrationQaSummary parsed,
            string etag,
            float realtimeNow)
        {
            QaStateUpdateResult result = default;
            if (parsed == null)
            {
                return ApplyHttpError(realtimeNow);
            }

            bool prevHeat = ShouldShowHeatmaps;
            bool prevOverview = ShouldShowOverview;

            bool sameSession = !string.IsNullOrEmpty(CurrentSessionId) &&
                               string.Equals(CurrentSessionId, parsed.SessionId, StringComparison.Ordinal);

            // Reject strictly older seq within the same session_id BEFORE touching LastEtag
            // or liveness timestamps so out-of-order responses can never corrupt ETag/304 keep-alive.
            if (sameSession && CurrentSeq >= 0 && parsed.Seq < CurrentSeq)
            {
                result.DroppedOutOfOrderSeq = true;
                LastTransitionReason = $"dropped_stale_seq:{parsed.Seq}<{CurrentSeq}";
                return result;
            }

            ConsecutiveFailures = 0;

            bool isNewNonEmptySession = !string.IsNullOrEmpty(parsed.SessionId) &&
                                        !string.Equals(CurrentSessionId, parsed.SessionId, StringComparison.Ordinal);

            // Auto-restore QA visibility when a brand-new active session starts after a prior session was manually hidden.
            if (parsed.IsActiveState &&
                isNewNonEmptySession &&
                !UserEnabled &&
                !string.IsNullOrEmpty(_suppressedSessionId) &&
                !string.Equals(_suppressedSessionId, parsed.SessionId, StringComparison.Ordinal))
            {
                UserEnabled = true;
                _suppressedSessionId = null;
            }

            if (parsed.IsActiveState)
            {
                if (!string.IsNullOrWhiteSpace(etag))
                {
                    LastEtag = etag.Trim();
                }
                LastValidContactRealtime = realtimeNow;
                _terminalEnteredRealtime = -1f;
                _activeTerminalKey = string.Empty;
                if (isNewNonEmptySession)
                {
                    _dismissedTerminalKey = string.Empty;
                }

                bool seqChanged = !sameSession || parsed.Seq > CurrentSeq || CurrentSummary == null;
                if (seqChanged)
                {
                    CurrentSummary = parsed;
                    CurrentSessionId = parsed.SessionId;
                    CurrentSeq = parsed.Seq;
                    result.DataChanged = true;
                }

                Phase = UserEnabled ? QaVisibilityPhase.ActiveVisible : QaVisibilityPhase.ActiveUserHidden;
                LastTransitionReason = seqChanged ? $"active_seq:{parsed.Seq}" : "active_heartbeat_200";
                result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
                return result;
            }

            if (parsed.IsTerminalState)
            {
                string terminalKey = $"{parsed.SessionId}:{parsed.State}";
                if (string.Equals(terminalKey, _dismissedTerminalKey, StringComparison.Ordinal))
                {
                    // Already displayed and auto-collapsed this terminal result; stay silently hidden.
                    ClearSessionData(keepDismissedKey: true);
                    Phase = QaVisibilityPhase.HiddenIdle;
                    LastTransitionReason = "terminal_already_dismissed";
                    result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
                    return result;
                }

                if (!string.IsNullOrWhiteSpace(etag))
                {
                    LastEtag = etag.Trim();
                }

                bool enteredFreshTerminal = !string.Equals(_activeTerminalKey, terminalKey, StringComparison.Ordinal) ||
                                            _terminalEnteredRealtime < 0f;
                if (enteredFreshTerminal)
                {
                    _terminalEnteredRealtime = realtimeNow;
                    _activeTerminalKey = terminalKey;
                }

                LastValidContactRealtime = realtimeNow;
                bool seqChanged = !sameSession || parsed.Seq > CurrentSeq || CurrentSummary == null || enteredFreshTerminal;
                if (seqChanged)
                {
                    CurrentSummary = parsed;
                    CurrentSessionId = parsed.SessionId;
                    CurrentSeq = parsed.Seq;
                    result.DataChanged = true;
                }

                Phase = UserEnabled ? QaVisibilityPhase.TerminalHoldVisible : QaVisibilityPhase.TerminalUserHidden;
                LastTransitionReason = $"terminal_hold:{parsed.State}";
                result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
                return result;
            }

            // Idle / active=false: silently hide and clear all grid state.
            bool hadData = CurrentSummary != null;
            ClearSessionData(keepDismissedKey: false);
            Phase = QaVisibilityPhase.HiddenIdle;
            LastTransitionReason = "idle_hidden";
            result.DataChanged = hadData;
            result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
            return result;
        }

        /// <summary>
        /// HTTP 304 Not Modified: seq has not incremented, no UI vertex rebuild needed,
        /// but if the current session is active we MUST refresh LastValidContactRealtime
        /// so stale_after_ms does not falsely expire an online idle-progress session.
        /// </summary>
        public QaStateUpdateResult ApplyHttp304(float realtimeNow, string responseEtag = null)
        {
            QaStateUpdateResult result = default;

            // If the 304 response carries an ETag that mismatches our accepted LastEtag,
            // do not refresh keep-alive so stale/mismatched cache state cannot keep old grids alive.
            if (!string.IsNullOrWhiteSpace(responseEtag) &&
                !string.IsNullOrEmpty(LastEtag) &&
                !string.Equals(responseEtag.Trim(), LastEtag, StringComparison.Ordinal))
            {
                LastTransitionReason = "ignored_304_etag_mismatch";
                return Tick(realtimeNow);
            }

            ConsecutiveFailures = 0;

            if (CurrentSummary != null && CurrentSummary.IsActiveState)
            {
                LastValidContactRealtime = realtimeNow;
                LastTransitionReason = "active_keepalive_304";
            }
            else if (Phase == QaVisibilityPhase.TerminalHoldVisible || Phase == QaVisibilityPhase.TerminalUserHidden)
            {
                LastValidContactRealtime = realtimeNow;
                LastTransitionReason = "terminal_keepalive_304";
                return Tick(realtimeNow);
            }
            else
            {
                LastTransitionReason = "idle_304";
            }

            return result;
        }

        public QaStateUpdateResult ApplyHttpError(float realtimeNow)
        {
            ConsecutiveFailures = Mathf.Min(ConsecutiveFailures + 1, 1000);
            LastTransitionReason = $"http_error:{ConsecutiveFailures}";
            return Tick(realtimeNow);
        }

        public QaStateUpdateResult Tick(float realtimeNow)
        {
            QaStateUpdateResult result = default;
            bool prevHeat = ShouldShowHeatmaps;
            bool prevOverview = ShouldShowOverview;

            if ((Phase == QaVisibilityPhase.ActiveVisible || Phase == QaVisibilityPhase.ActiveUserHidden) &&
                CurrentSummary != null &&
                LastValidContactRealtime >= 0f)
            {
                float elapsed = realtimeNow - LastValidContactRealtime;
                if (elapsed > CurrentSummary.StaleAfterSeconds)
                {
                    ClearSessionData(keepDismissedKey: false);
                    Phase = QaVisibilityPhase.HiddenIdle;
                    LastTransitionReason = $"stale_timeout:{elapsed:F2}s";
                    result.DataChanged = true;
                    result.ClearedByStaleTimeout = true;
                    result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
                    return result;
                }
            }

            if ((Phase == QaVisibilityPhase.TerminalHoldVisible || Phase == QaVisibilityPhase.TerminalUserHidden) &&
                _terminalEnteredRealtime >= 0f)
            {
                float held = realtimeNow - _terminalEnteredRealtime;
                if (held >= TerminalHoldSeconds)
                {
                    _dismissedTerminalKey = _activeTerminalKey;
                    ClearSessionData(keepDismissedKey: true);
                    Phase = QaVisibilityPhase.HiddenIdle;
                    LastTransitionReason = $"terminal_collapsed:{held:F2}s";
                    result.DataChanged = true;
                    result.CollapsedAfterTerminalHold = true;
                    result.VisibilityChanged = prevHeat != ShouldShowHeatmaps || prevOverview != ShouldShowOverview;
                    return result;
                }
            }

            return result;
        }

        public float ComputeNextPollDelaySeconds()
        {
            bool isActive = Phase == QaVisibilityPhase.ActiveVisible || Phase == QaVisibilityPhase.ActiveUserHidden;
            bool isTerminal = Phase == QaVisibilityPhase.TerminalHoldVisible || Phase == QaVisibilityPhase.TerminalUserHidden;

            if (ConsecutiveFailures > 0)
            {
                float[] schedule = (isActive || isTerminal)
                    ? ActiveFailureBackoffSeconds
                    : IdleFailureBackoffSeconds;
                int index = Mathf.Clamp(ConsecutiveFailures - 1, 0, schedule.Length - 1);
                return schedule[index];
            }

            if (isActive)
            {
                return ActivePollIntervalSeconds;
            }
            if (isTerminal)
            {
                return TerminalHoldPollIntervalSeconds;
            }
            return IdleProbeIntervalSeconds;
        }

        private void ClearSessionData(bool keepDismissedKey)
        {
            CurrentSummary = null;
            CurrentSessionId = string.Empty;
            CurrentSeq = -1;
            LastEtag = string.Empty;
            LastValidContactRealtime = -1f;
            _terminalEnteredRealtime = -1f;
            _activeTerminalKey = string.Empty;
            if (!keepDismissedKey)
            {
                _dismissedTerminalKey = string.Empty;
            }
        }
    }
}
