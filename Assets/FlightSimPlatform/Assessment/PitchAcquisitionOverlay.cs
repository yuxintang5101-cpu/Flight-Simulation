using System;
using System.Globalization;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Unity;
using UnityEngine;

namespace FlightSim.Platform.Assessment
{
    /// <summary>Self-started manual acquisition trials; the plot is an angular error scale, not a HUD pixel measurement.</summary>
    [DisallowMultipleComponent]
    public sealed class PitchAcquisitionOverlay : MonoBehaviour
    {
        private const float PanelWidth = 380f;
        private const float SettingsHeight = 486f;
        private const float CompactHeight = 342f;
        private bool settingsVisible = true;
        private bool positioned;
        private bool defaultsLoaded;
        private GomsRealtimeAssessment assessment;
        private FlightSimulationHost host;
        private Rect windowRect = new Rect(0f, 18f, PanelWidth, SettingsHeight);
        private string targetText = "10";
        private string toleranceText = "1";
        private string inputError = string.Empty;
        private string operationError = string.Empty;
        private float nextBindTime;
        private Texture2D windowTexture;
        private GUIStyle windowStyle, titleStyle, bodyStyle, smallStyle, goodStyle, warningStyle, fieldStyle;

        private void Awake()
        {
            assessment = GetComponent<GomsRealtimeAssessment>();
            BindReferences();
        }

        private void Update()
        {
            // F9 records flight data and F10 inserts a recorder marker.
            if (Input.GetKeyDown(KeyCode.F11)) settingsVisible = !settingsVisible;
            if (Time.unscaledTime >= nextBindTime)
            {
                BindReferences();
                nextBindTime = Time.unscaledTime + 1f;
            }
        }

        private void BindReferences()
        {
            if (assessment == null) assessment = GetComponent<GomsRealtimeAssessment>();
            if (host == null) host = FindObjectOfType<FlightSimulationHost>();
            PitchAcquisitionConfig config = assessment?.Config?.pitchAcquisition;
            if (!defaultsLoaded && config != null)
            {
                targetText = config.targetPitchDeg.ToString("0.###", CultureInfo.InvariantCulture);
                toleranceText = config.toleranceDeg.ToString("0.###", CultureInfo.InvariantCulture);
                defaultsLoaded = true;
            }
        }

        private void OnDestroy()
        {
            if (windowTexture != null) Destroy(windowTexture);
        }

        private void OnGUI()
        {
            if (assessment == null || Screen.width <= 0 || Screen.height <= 0) return;
            EnsureStyles();
            // Keep controls reachable on small windows without pretending scaled UI units are physical HUD pixels.
            float scale = CalculateDisplayScale(Screen.width, Screen.height);
            float logicalWidth = Screen.width / scale;
            float logicalHeight = Screen.height / scale;
            windowRect.width = PanelWidth;
            windowRect.height = settingsVisible ? SettingsHeight : CompactHeight;
            if (!positioned)
            {
                windowRect.x = logicalWidth - PanelWidth - 18f;
                positioned = true;
            }
            windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, logicalWidth - windowRect.width));
            windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, logicalHeight - windowRect.height));
            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f)) * oldMatrix;
            try { windowRect = GUI.Window(GetInstanceID(), windowRect, DrawWindow, string.Empty, windowStyle); }
            finally { GUI.matrix = oldMatrix; }
        }

        // Settings visibility must not change the error scale's physical display gain.
        private static float CalculateDisplayScale(int width, int height)
        {
            return Mathf.Max(0.05f, Mathf.Min(1f, width / 400f, height / (SettingsHeight + 18f)));
        }

        private void DrawWindow(int id)
        {
            PitchAcquisitionTrial trial = assessment.PitchTrial;
            PitchTrialResult result = trial?.Result;
            PitchAcquisitionConfig config = assessment.Config?.pitchAcquisition;
            bool active = trial != null && trial.IsActive;
            bool hasSnapshot = host != null && host.HasLatestSnapshot;
            AircraftSnapshot snapshot = hasSnapshot ? host.LatestSnapshot : default(AircraftSnapshot);
            float pitch = hasSnapshot ? (float)(snapshot.Fast.PitchRad * Mathf.Rad2Deg) : float.NaN;
            float rate = hasSnapshot ? (float)GomsRealtimeAssessment.PitchRateDegPerS(snapshot.Fast) : float.NaN;

            GUI.Label(new Rect(12f, 7f, 245f, 25f), "俯仰目标获取 · 费茨试验", titleStyle);
            if (GUI.Button(new Rect(282f, 8f, 86f, 23f), settingsVisible ? "F11 收起" : "F11 设置"))
                settingsVisible = !settingsVisible;
            GUI.Label(new Rect(12f, 34f, 356f, 20f), hasSnapshot
                ? $"当前俯仰 {pitch:+0.00;-0.00;0.00}°    变化率 {rate:+0.00;-0.00;0.00}°/s"
                : "等待飞行状态数据……", bodyStyle);
            string phase = active ? "运行 · 正在计时"
                : assessment.IsPitchPrepared ? "冻结准备 · 设置目标后开始"
                : assessment.IsPitchExperimentFrozen && result != null && result.status == "completed" ? "完成冻结 · 下一次请先复位"
                : assessment.IsPitchExperimentFrozen ? "结束冻结 · 下一次请先复位"
                : "未准备 · 请先复位飞机";
            GUI.Label(new Rect(12f, 56f, 356f, 20f), "状态：" + phase, active || assessment.IsPitchPrepared ? goodStyle : bodyStyle);

            if (result != null)
            {
                string state = active ? "目标提示" : result.status == "completed" ? "上次完成" : "上次结束";
                GUI.Label(new Rect(12f, 77f, 356f, 20f),
                    $"{state}  {result.targetPitchDeg:+0.##;-0.##;0}° ± {result.toleranceDeg:0.###}°", active ? goodStyle : bodyStyle);
                DrawErrorScale(new Rect(12f, 100f, 356f, 47f), result, pitch, rate, hasSnapshot);
                GUI.Label(new Rect(12f, 148f, 356f, 18f),
                    $"稳定条件：变化率 ≤ {result.rateToleranceDegPerS:0.##}°/s，持续 {result.dwellTimeS:0.##}s", smallStyle);
                float progress = result.status == "completed" ? 1f
                    : active && result.dwellTimeS > 0f ? Mathf.Clamp01((float)(trial.DwellProgressS / result.dwellTimeS)) : 0f;
                Fill(new Rect(12f, 170f, 356f, 6f), new Color(0.13f, 0.2f, 0.24f));
                Fill(new Rect(12f, 170f, 356f * progress, 6f), new Color(0.2f, 0.85f, 0.53f));
                GUI.Label(new Rect(12f, 180f, 356f, 18f),
                    $"保持进度 {progress * 100f:0}%   ID {result.indexOfDifficulty:0.000} bit", smallStyle);
                GUI.Label(new Rect(12f, 200f, 356f, 18f),
                    $"开始→稳定 {result.elapsedS:0.00}s   预测 {result.predictedTimeS:0.00}s" +
                    (result.coefficientsCalibrated ? string.Empty : "（未标定）"), bodyStyle);
            }
            else
            {
                GUI.Label(new Rect(12f, 78f, 356f, 56f),
                    "先点击“复位并准备”，飞机会冻结在统一起点。\n输入目标和容差，杆回中、油门就位后开始。", bodyStyle);
                GUI.Label(new Rect(12f, 142f, 356f, 66f),
                    "开始时解除冻结并计时；达标后自动冻结。\n计时包含操纵、飞机响应、修正和稳定保持。\n每次试验都按“复位并准备 → 开始试验”操作。", smallStyle);
            }

            if (settingsVisible) DrawSettings(config, active);
            else
            {
                bool parsed = TryInputs(out float target, out float tolerance);
                DrawTrialButtons(229f, active, parsed, target, tolerance);
                GUI.Label(new Rect(12f, 261f, 356f, 21f), active ? "目标与容差在本次试验内固定"
                    : parsed ? $"下次目标 {target:+0.##;-0.##;0}° ± {tolerance:0.###}°（F11 设置）" : "F11 展开设置，修正目标与容差", smallStyle);
                GUI.Label(new Rect(12f, 285f, 356f, 47f), FeedbackMessage(active, parsed),
                    !parsed || operationError.Length > 0 ? warningStyle : smallStyle);
            }
            GUI.DragWindow(new Rect(0f, 0f, 272f, 30f));
        }

        private void DrawSettings(PitchAcquisitionConfig config, bool active)
        {
            bool oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && !active;
            string previousTarget = targetText;
            string previousTolerance = toleranceText;
            GUI.Label(new Rect(12f, 230f, 58f, 23f), "目标 °", smallStyle);
            targetText = GUI.TextField(new Rect(70f, 229f, 92f, 24f), targetText, 12, fieldStyle);
            GUI.Label(new Rect(178f, 230f, 82f, 23f), "容差 ±°", smallStyle);
            toleranceText = GUI.TextField(new Rect(260f, 229f, 108f, 24f), toleranceText, 12, fieldStyle);
            if (targetText != previousTarget || toleranceText != previousTolerance) operationError = string.Empty;
            bool parsed = TryInputs(out float target, out float tolerance);
            GUI.enabled = oldEnabled;
            DrawTrialButtons(261f, active, parsed, target, tolerance);
            FlightExperimentBaseline baseline = config?.baseline;
            string baselineText = baseline == null ? "等待统一初始状态配置……"
                : $"统一起点：俯仰 {baseline.initialPitchDeg:0.##}°，空速 {baseline.trueAirspeedMps:0.#} m/s\n椭球高 {baseline.ellipsoidHeightM:0.#} m；杆回中，油门到 {baseline.throttleNormalized * 100f:0.#}%";
            GUI.Label(new Rect(12f, 293f, 356f, 35f), baselineText, smallStyle);
            GUI.Label(new Rect(12f, 332f, 356f, 45f), FeedbackMessage(active, parsed),
                !parsed || operationError.Length > 0 ? warningStyle : smallStyle);

            PitchTrialResult activeResult = active ? assessment.PitchTrial.Result : null;
            float a = activeResult != null ? activeResult.fittsASeconds : config != null ? config.fittsASeconds : 0f;
            float b = activeResult != null ? activeResult.fittsBSecondsPerBit : config != null ? config.fittsBSecondsPerBit : 0f;
            bool calibrated = activeResult != null ? activeResult.coefficientsCalibrated : config != null && config.coefficientsCalibrated;
            GUI.Label(new Rect(12f, 381f, 356f, 19f),
                $"a={a:0.###} s   b={b:0.###} s/bit   " + (calibrated ? "已标定" : "示例系数，尚未标定"), calibrated ? smallStyle : warningStyle);
            GUI.Label(new Rect(12f, 404f, 356f, 42f),
                "首次准备会归档当前飞行，进入独立手动实验。\n完成或中止后自动冻结；下一次需重新复位。", smallStyle);

            int completed = 0;
            for (int i = 0; i < assessment.PitchTrials.Count; i++)
                if (assessment.PitchTrials[i].status == "completed") completed++;
            GUI.Label(new Rect(12f, 455f, 240f, 22f), $"完成 {completed} 次 / 共 {assessment.PitchTrials.Count} 次", smallStyle);
            GUI.enabled = oldEnabled && !string.IsNullOrEmpty(assessment.PitchSamplesPath);
            if (GUI.Button(new Rect(258f, 454f, 110f, 23f), new GUIContent("复制日志路径", assessment.PitchSamplesPath)))
                GUIUtility.systemCopyBuffer = assessment.PitchSamplesPath;
            GUI.enabled = oldEnabled;
        }

        private void DrawTrialButtons(float y, bool active, bool parsed, float target, float tolerance)
        {
            bool oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && !active && assessment.CanPreparePitchTrial;
            if (GUI.Button(new Rect(12f, y, 114f, 26f), new GUIContent("复位并准备", "首次准备会归档当前飞行并进入独立实验；每次都恢复相同状态并冻结。")))
            {
                if (assessment.PreparePitchTrial())
                {
                    operationError = string.Empty;
                    GUI.FocusControl(null);
                }
                else operationError = assessment.PitchStatusMessage;
            }
            GUI.enabled = oldEnabled && !active && parsed && assessment.CanStartPitchTrial;
            if (GUI.Button(new Rect(134f, y, 114f, 26f), "开始试验"))
            {
                inputError = string.Empty;
                if (assessment.StartPitchTrial(target, tolerance))
                {
                    operationError = string.Empty;
                    GUI.FocusControl(null);
                }
                else operationError = assessment.PitchStatusMessage;
            }
            GUI.enabled = oldEnabled && active;
            if (GUI.Button(new Rect(256f, y, 112f, 26f), "中止试验")) assessment.AbortPitchTrial("operator_abort");
            GUI.enabled = oldEnabled;
        }

        private string FeedbackMessage(bool active, bool parsed)
        {
            PitchAcquisitionConfig config = assessment.Config?.pitchAcquisition;
            if (config == null || !config.enabled) return "配置未启用俯仰目标获取评估。";
            if (!active && !parsed) return inputError;
            if (operationError.Length > 0) return operationError;
            PitchTrialResult result = assessment.PitchTrial?.Result;
            if (!active && !assessment.IsPitchPrepared && assessment.IsPitchExperimentFrozen && result != null)
            {
                if (result.status == "completed") return "上次试验完成，飞机已冻结。请复位准备下一次。";
                string state = result.status == "timeout" ? "超时" : "中止";
                string reason = result.status == "timeout" ? "达到试验时限"
                    : result.reason == "operator_abort" ? "手动中止"
                    : string.IsNullOrEmpty(result.reason) ? "未达到完成条件" : result.reason;
                return $"上次试验{state}：{reason}。请复位准备下一次。";
            }
            return assessment.PitchPreparationMessage;
        }

        private bool TryInputs(out float target, out float tolerance)
        {
            target = 0f;
            tolerance = 0f;
            if (!TryNumber(targetText, out target) || float.IsNaN(target) || float.IsInfinity(target) || Mathf.Abs(target) > 90f)
            {
                inputError = "目标俯仰角应为 -90° 到 90° 之间的数值。";
                return false;
            }
            if (!TryNumber(toleranceText, out tolerance) || float.IsNaN(tolerance) || float.IsInfinity(tolerance) || tolerance <= 0f)
            {
                inputError = "容差应为大于 0 的数值；目标带完整宽度 W=2×容差。";
                return false;
            }
            inputError = string.Empty;
            return true;
        }

        private static bool TryNumber(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }

        private void DrawErrorScale(Rect area, PitchTrialResult result, float pitch, float rate, bool hasSnapshot)
        {
            float center = area.x + area.width * 0.5f;
            float halfWidth = area.width * 0.5f;
            // Fixed display gain across amplitudes and target widths. Auto-fitting
            // the scale to each target would change an experimental condition.
            float range = halfWidth / Mathf.Max(0.01f, result.pixelsPerDegree);
            float bandHalf = Mathf.Min(halfWidth, halfWidth * result.toleranceDeg / range);
            Fill(new Rect(area.x, area.y + 19f, area.width, 12f), new Color(0.12f, 0.18f, 0.22f));
            Fill(new Rect(center - bandHalf, area.y + 17f, bandHalf * 2f, 16f), new Color(0.16f, 0.49f, 0.35f));
            Fill(new Rect(center, area.y + 15f, 1f, 20f), new Color(0.4f, 0.95f, 0.65f));
            GUI.Label(new Rect(area.x, area.y, area.width, 17f), "相对目标的俯仰误差（角度示意）", smallStyle);
            GUI.Label(new Rect(area.x, area.y + 32f, 75f, 16f), $"−{range:0.#}°", smallStyle);
            GUI.Label(new Rect(center - 10f, area.y + 32f, 34f, 16f), "0°", smallStyle);
            GUI.Label(new Rect(area.xMax - 65f, area.y + 32f, 65f, 16f), $"+{range:0.#}°", smallStyle);
            if (!hasSnapshot || float.IsNaN(pitch) || float.IsInfinity(pitch)) return;
            float error = pitch - result.targetPitchDeg;
            float x = center + halfWidth * Mathf.Clamp(error / range, -1f, 1f);
            bool stable = Mathf.Abs(error) <= result.toleranceDeg && Mathf.Abs(rate) <= result.rateToleranceDegPerS;
            Fill(new Rect(Mathf.Clamp(x - 2f, area.x, area.xMax - 4f), area.y + 15f, 4f, 20f),
                stable ? new Color(0.3f, 1f, 0.65f) : new Color(1f, 0.71f, 0.28f));
        }

        private void EnsureStyles()
        {
            if (windowStyle != null) return;
            windowTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            windowTexture.SetPixel(0, 0, new Color(0.025f, 0.045f, 0.06f, 0.96f));
            windowTexture.Apply();
            windowStyle = new GUIStyle(GUI.skin.window) { normal = { background = windowTexture } };
            titleStyle = LabelStyle(17, Color.white, FontStyle.Bold);
            bodyStyle = LabelStyle(14, new Color(0.9f, 0.96f, 0.98f), FontStyle.Normal);
            smallStyle = LabelStyle(12, new Color(0.73f, 0.82f, 0.87f), FontStyle.Normal);
            goodStyle = LabelStyle(15, new Color(0.3f, 1f, 0.64f), FontStyle.Bold);
            warningStyle = LabelStyle(12, new Color(1f, 0.72f, 0.34f), FontStyle.Normal);
            fieldStyle = new GUIStyle(GUI.skin.textField) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
        }

        private static GUIStyle LabelStyle(int size, Color color, FontStyle fontStyle)
        {
            return new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = fontStyle,
                normal = { textColor = color },
                wordWrap = true,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
        }

        private static void Fill(Rect area, Color color)
        {
            Color oldColor = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = oldColor;
        }
    }
}
