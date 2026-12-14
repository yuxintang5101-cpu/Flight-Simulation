using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Core;
using FlightSim.Platform.Unity;
using UnityEngine;

namespace FlightSim.Platform.Assessment
{
    [DefaultExecutionOrder(1500)]
    [DisallowMultipleComponent]
    public sealed partial class GomsRealtimeAssessment : MonoBehaviour
    {
        private const string ConfigRelativePath = "FlightSim/GomsAssessmentConfig.json";
        private readonly List<GomsAssessmentStepState> steps = new List<GomsAssessmentStepState>();
        private readonly List<GomsTimelineEntry> timeline = new List<GomsTimelineEntry>();
        private FlightSimulationHost host;
        private GomsAssessmentConfig config;
        private float sessionStartTime;
        private float previousAcceptedTime;
        private int expectedIndex;
        private int completedRequired;
        private int requiredCount;
        private int rejectedCount;
        private int outOfSequenceCount;
        private float predictedElapsedS;
        private float actualElapsedS;
        private GomsObservedAction lastAction;
        private bool hasLastAction;
        private bool engineWasRunning;
        private bool hasEngineState;
        private bool hasControlSample;
        private float nextControlSampleTime;
        private double sampledPitch;
        private double sampledRoll;
        private double sampledYaw;
        private double sampledThrottle;
        private double sampledWheelBrake;
        private double sampledSpeedBrake;
        private int recordedActionCount;
        private StreamWriter eventWriter;
        private FlightSessionController flightSession;
        private int flightGeneration;
        private string flightTitle = string.Empty;
        private string startedUtc = string.Empty;
        private string eventLogPath = string.Empty;
        private string reportPath = string.Empty;
        private bool reportSessionOpen;
        private bool reportDirty;
        private float nextReportWriteTime;

        public GomsAssessmentConfig Config => config;
        public IReadOnlyList<GomsAssessmentStepState> Steps => steps;
        public IReadOnlyList<GomsTimelineEntry> Timeline => timeline;
        public int ExpectedIndex => expectedIndex;
        public int CompletedRequired => completedRequired;
        public int RequiredCount => requiredCount;
        public int RejectedCount => rejectedCount;
        public int OutOfSequenceCount => outOfSequenceCount;
        public int RecordedActionCount => recordedActionCount;
        public string ReportPath => reportPath;
        public float PredictedElapsedS => predictedElapsedS;
        public float ActualElapsedS => actualElapsedS;
        public bool HasLastAction => hasLastAction;
        public GomsObservedAction LastAction => lastAction;
        public float CompletionRatio => requiredCount <= 0 ? 1f : (float)completedRequired / requiredCount;
        public float TrialScore
        {
            get
            {
                float timingAgreement = predictedElapsedS <= 0.001f || actualElapsedS <= 0.001f
                    ? 0f
                    : Mathf.Clamp01(1f - Mathf.Abs(actualElapsedS - predictedElapsedS) / Mathf.Max(predictedElapsedS, 0.1f));
                return Mathf.Clamp(CompletionRatio * 70f + timingAgreement * 30f - rejectedCount * 4f - outOfSequenceCount * 5f, 0f, 100f);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindObjectOfType<GomsRealtimeAssessment>() != null) return;
            GameObject root = new GameObject("GOMS Realtime Assessment");
            DontDestroyOnLoad(root);
            root.AddComponent<GomsRealtimeAssessment>();
            root.AddComponent<GomsTimelineAssessmentOverlay>();
        }

        private void Awake()
        {
            LoadConfig();
            ResetSession();
            TryBindHost();
            TryBindFlightSession();
            if (GetComponent<PitchAcquisitionOverlay>() == null) gameObject.AddComponent<PitchAcquisitionOverlay>();
        }

        private void Update()
        {
            if (host == null) TryBindHost();
            if (flightSession == null) TryBindFlightSession();
            UpdatePitchTrial();
            if (host != null && Time.unscaledTime >= nextControlSampleTime) SamplePilotControls();
            if (reportSessionOpen && reportDirty && Time.unscaledTime >= nextReportWriteTime)
                SaveReport(false, string.Empty);
        }

        private void OnApplicationQuit()
        {
            FinishReport("退出运行模式");
        }

        private void OnDestroy()
        {
            FinishReport("退出运行模式");
            UnbindFlightSession();
            UnbindHost();
            CloseWriter();
        }

        public void ResetSession()
        {
            FinishReport("手动重置评估");
            ResetPitchTrials();
            steps.Clear();
            timeline.Clear();
            requiredCount = 0;
            if (config == null) config = CreateDefaultConfig();
            if (config.steps == null) config.steps = Array.Empty<GomsAssessmentStepConfig>();
            for (int i = 0; i < config.steps.Length; i++)
            {
                GomsAssessmentStepConfig step = config.steps[i] ?? new GomsAssessmentStepConfig();
                steps.Add(new GomsAssessmentStepState { Config = step });
                if (step.required) requiredCount++;
            }
            expectedIndex = FindNextRequired(0);
            completedRequired = 0;
            rejectedCount = 0;
            outOfSequenceCount = 0;
            predictedElapsedS = 0f;
            actualElapsedS = 0f;
            hasLastAction = false;
            hasControlSample = false;
            recordedActionCount = 0;
            nextControlSampleTime = 0f;
            sessionStartTime = Time.unscaledTime;
            previousAcceptedTime = sessionStartTime;
            OpenWriter();
        }

        private void TryBindFlightSession()
        {
            FlightSessionController candidate = FindObjectOfType<FlightSessionController>();
            if (candidate == null || ReferenceEquals(candidate, flightSession)) return;
            UnbindFlightSession();
            flightSession = candidate;
            flightSession.ScreenChanged += OnFlightScreenChanged;
            OnFlightScreenChanged();
        }

        private void UnbindFlightSession()
        {
            if (flightSession == null) return;
            flightSession.ScreenChanged -= OnFlightScreenChanged;
            flightSession = null;
        }

        private void OnFlightScreenChanged()
        {
            if (flightSession == null || flightSession.SessionGeneration <= 0) return;
            int generation = flightSession.SessionGeneration;
            if (generation != flightGeneration)
            {
                if (flightGeneration > 0 || !reportSessionOpen) ResetSession();
                flightGeneration = generation;
                flightTitle = flightSession.CurrentTitle;
                reportDirty = true;
                SaveReport(false, string.Empty);
            }
            if (flightSession.Screen == FlightScreen.Debrief || flightSession.Screen == FlightScreen.Home)
                FinishReport("飞行结束");
        }

        private void TryBindHost()
        {
            FlightSimulationHost candidate = FindObjectOfType<FlightSimulationHost>();
            if (candidate == null || ReferenceEquals(candidate, host)) return;
            UnbindHost();
            host = candidate;
            host.PilotActionSubmitted += OnPilotActionSubmitted;
            host.SnapshotUpdated += OnSnapshotUpdated;
            host.SimulationServiceChanged += OnPitchSimulationChanged;
            if (host.HasLatestSnapshot) ObserveEngineState(host.LatestSnapshot, false);
        }

        private void UnbindHost()
        {
            if (host == null) return;
            host.PilotActionSubmitted -= OnPilotActionSubmitted;
            host.SnapshotUpdated -= OnSnapshotUpdated;
            host.SimulationServiceChanged -= OnPitchSimulationChanged;
            AbortPitchTrial("飞行数据源已断开");
            if (!preparingPitchTrial) host.ExitExperiment();
            host = null;
        }

        private void OnPilotActionSubmitted(string action, string source, CommandResult result)
        {
            Observe(new GomsObservedAction(action, source, result.Accepted, result.Code, result.Message, Time.unscaledTime));
        }

        private void OnSnapshotUpdated(AircraftSnapshot snapshot)
        {
            ObserveEngineState(snapshot, true);
            SamplePitchTrial(snapshot);
        }

        private void ObserveEngineState(AircraftSnapshot snapshot, bool emitTransition)
        {
            bool running = snapshot.Systems.Propulsion.EngineRunning;
            if (emitTransition && hasEngineState && running && !engineWasRunning)
                Observe(new GomsObservedAction("engine.start", "aircraft-state", true, 0, "Engine running confirmed.", Time.unscaledTime));
            engineWasRunning = running;
            hasEngineState = true;
        }

        private void Observe(GomsObservedAction observed)
        {
            lastAction = observed;
            hasLastAction = true;
            reportDirty = true;
            WriteEvent(observed);
            // Axis changes are telemetry, not separate 0.20 s aimed movements.
            if (observed.Action == "control.pitch") return;
            if (pitchTrial.IsActive)
            {
                // Simultaneous trim/energy corrections belong to the measured
                // closed loop, so do not add another serial KLM duration.
                if (observed.Source == "continuous-control" || observed.Action.StartsWith("control.", StringComparison.Ordinal)) return;
                AbortPitchTrial("试验中执行了其他座舱任务：" + observed.Action);
            }

            int matched = FindStep(observed.Action);
            if (!observed.Accepted)
            {
                rejectedCount++;
                if (matched >= 0)
                {
                    steps[matched].Rejected = true;
                    steps[matched].Message = observed.Message;
                    steps[matched].Source = observed.Source;
                }
                return;
            }

            recordedActionCount++;
            float actionTimeS = Mathf.Max(0f, observed.TimeS - previousAcceptedTime);
            previousAcceptedTime = observed.TimeS;
            actualElapsedS += actionTimeS;
            GomsAssessmentStepConfig observedConfig = matched >= 0
                ? steps[matched].Config
                : CreateObservedStep(observed.Action);
            float stepStartS = predictedElapsedS;
            float stepDurationS = Mathf.Max(0.05f, observedConfig.predictedTimeS);
            predictedElapsedS += stepDurationS;
            timeline.Add(BuildTimelineEntry(observedConfig, stepStartS, stepDurationS));

            if (matched < 0 || steps[matched].Completed) return;
            GomsAssessmentStepState state = steps[matched];
            state.Completed = true;
            state.Source = observed.Source;
            state.Message = observed.Message;
            state.ActualTimeS = actionTimeS;
            if (state.Config.required) completedRequired++;
            if (matched != expectedIndex && state.Config.required)
            {
                state.OutOfSequence = true;
                outOfSequenceCount++;
            }
            expectedIndex = FindNextRequired(expectedIndex);
        }

        private int FindStep(string action)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (!steps[i].Completed && string.Equals(steps[i].Config.action, action, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        private static GomsTimelineEntry BuildTimelineEntry(GomsAssessmentStepConfig step, float startS, float durationS)
        {
            var entry = new GomsTimelineEntry
            {
                StepId = step.id,
                Label = step.label,
                StartS = startS,
                EndS = startS + durationS
            };
            string[] tokens = (step.operators ?? string.Empty).Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) tokens = new[] { "S" };
            float totalWeight = 0f;
            float[] weights = new float[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                weights[i] = PhaseWeight(tokens[i]);
                totalWeight += weights[i];
            }
            float cursor = startS;
            for (int i = 0; i < tokens.Length; i++)
            {
                string phase = NormalizePhase(tokens[i]);
                float segmentDuration = i == tokens.Length - 1
                    ? entry.EndS - cursor
                    : durationS * weights[i] / Mathf.Max(0.001f, totalWeight);
                entry.Segments.Add(new GomsTimelineSegment
                {
                    Phase = phase,
                    Label = phase,
                    StartS = cursor,
                    EndS = cursor + segmentDuration
                });
                cursor += segmentDuration;
            }
            return entry;
        }

        private static float PhaseWeight(string token)
        {
            switch (NormalizePhase(token))
            {
                case "Perception": return 0.20f;
                case "Cognition": return 0.35f;
                case "Motor Hand": return 0.20f;
                case "Motor Eye": return 0.10f;
                case "Motor Speech": return 0.40f;
                case "System": return 0.10f;
                default: return 0.10f;
            }
        }

        private static string NormalizePhase(string token)
        {
            string value = (token ?? string.Empty).Trim().ToUpperInvariant();
            if (value == "P" || value == "PERCEPTION" || value == "V_C" || value == "EDIT_VERIFY") return "Perception";
            if (value == "C" || value == "COGNITION" || value == "M_PSY" || value == "COGN_CYCLE") return "Cognition";
            if (value == "M-H" || value == "MH" || value == "MOTOR_HAND" || value == "B_S" || value == "SWITCH" || value == "H_G" || value == "T_P" || value == "T_M" || value == "T_SWIPE" || value == "T_L" || value == "K") return "Motor Hand";
            if (value == "M-E" || value == "ME" || value == "MOTOR_EYE" || value == "ES" || value == "H_S") return "Motor Eye";
            if (value == "M-S" || value == "MS" || value == "MOTOR_SPEECH" || value == "V_D") return "Motor Speech";
            return "System";
        }

        private void SamplePilotControls()
        {
            nextControlSampleTime = Time.unscaledTime + 0.15f;
            PilotControlInput input = host.LatestPilotControlInput;
            if (!hasControlSample)
            {
                sampledPitch = input.PitchNormalized;
                sampledRoll = input.RollNormalized;
                sampledYaw = input.YawNormalized;
                sampledThrottle = input.ThrottleNormalized;
                sampledWheelBrake = input.WheelBrakeNormalized;
                sampledSpeedBrake = input.SpeedBrakeNormalized;
                hasControlSample = true;
                return;
            }
            SampleControl("control.pitch", "俯仰操纵", input.PitchNormalized, ref sampledPitch, 0.12);
            SampleControl("control.roll", "滚转操纵", input.RollNormalized, ref sampledRoll, 0.12);
            SampleControl("control.yaw", "偏航操纵", input.YawNormalized, ref sampledYaw, 0.12);
            SampleControl("control.throttle", "油门调节", input.ThrottleNormalized, ref sampledThrottle, 0.08);
            SampleControl("control.wheel_brake", "机轮刹车", input.WheelBrakeNormalized, ref sampledWheelBrake, 0.12);
            SampleControl("control.speed_brake", "减速板", input.SpeedBrakeNormalized, ref sampledSpeedBrake, 0.12);
        }

        private void SampleControl(string action, string label, double value, ref double previous, double threshold)
        {
            if (Math.Abs(value - previous) < threshold) return;
            previous = value;
            Observe(new GomsObservedAction(action, "continuous-control", true, 0,
                label + " " + value.ToString("0.00", CultureInfo.InvariantCulture), Time.unscaledTime));
        }

        private static GomsAssessmentStepConfig CreateObservedStep(string action)
        {
            string label = action;
            string operators = "B_s + R1 + R2";
            float time = 0.35f;
            switch (action)
            {
                case "control.roll": label = "滚转操纵"; operators = "B_s"; time = 0.20f; break;
                case "control.yaw": label = "偏航操纵"; operators = "B_s"; time = 0.20f; break;
                case "control.throttle": label = "油门调节"; operators = "H_g + T_swipe"; time = 0.30f; break;
                case "control.wheel_brake": label = "机轮刹车"; operators = "B_s"; time = 0.20f; break;
                case "control.speed_brake": label = "减速板"; operators = "SWITCH + R1 + R2"; time = 0.40f; break;
                case "display.focus": label = "进入/退出下显示器"; operators = "H_s + B_s + R1"; time = 0.45f; break;
                case "display.navigate": label = "下显示器导航"; operators = "H_s + B_s"; time = 0.30f; break;
                case "camera.cycle": label = "切换视角"; operators = "B_s + R1 + R2"; time = 0.40f; break;
                case "automation.toggle": label = "自动驾驶接通/断开"; operators = "B_s + R1 + V_c"; time = 0.55f; break;
                default:
                    if (action.StartsWith("display.", StringComparison.Ordinal))
                    {
                        label = "下显示器操作";
                        operators = "H_s + H_g + T_p + R1 + R2 + V_c + H_g";
                        time = 0.75f;
                    }
                    break;
            }
            return Step("observed-" + action, label, action, operators, time, false);
        }

        private int FindNextRequired(int start)
        {
            for (int i = Mathf.Max(0, start); i < steps.Count; i++)
                if (steps[i].Config.required && !steps[i].Completed) return i;
            for (int i = 0; i < steps.Count; i++)
                if (steps[i].Config.required && !steps[i].Completed) return i;
            return steps.Count;
        }

        private void LoadConfig()
        {
            config = null;
            try
            {
                string path = Path.Combine(Application.streamingAssetsPath, ConfigRelativePath);
                if (File.Exists(path)) config = JsonUtility.FromJson<GomsAssessmentConfig>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception exception)
            {
                Debug.LogWarning("GOMS assessment configuration could not be loaded: " + exception.Message, this);
            }
            if (config == null || config.steps == null || config.steps.Length == 0)
                config = CreateDefaultConfig();
            if (config.pitchAcquisition == null) config.pitchAcquisition = new PitchAcquisitionConfig();
        }

        private void OpenWriter()
        {
            CloseWriter();
            try
            {
                string directory = FlightSimOutputPaths.GomsAssessment;
                Directory.CreateDirectory(directory);
                string stem = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                eventLogPath = Path.Combine(directory, stem + "-events.ndjson");
                reportPath = Path.Combine(directory, stem + "-report.json");
                startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                eventWriter = new StreamWriter(eventLogPath, false, new UTF8Encoding(false)) { AutoFlush = true };
                reportSessionOpen = true;
                OpenPitchWriter(directory, stem);
                reportDirty = true;
                SaveReport(false, string.Empty);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("GOMS assessment output disabled: " + exception.Message, this);
                CloseWriter();
                reportSessionOpen = false;
            }
        }

        private void FinishReport(string reason)
        {
            if (!reportSessionOpen) return;
            AbortPitchTrial(reason);
            if (!preparingPitchTrial) host?.ExitExperiment();
            SaveReport(true, reason);
            reportSessionOpen = false;
            CloseWriter();
        }

        private void SaveReport(bool complete, string reason)
        {
            if (!reportSessionOpen || string.IsNullOrEmpty(reportPath)) return;
            var result = new GomsAssessmentReport
            {
                schemaVersion = 2,
                taskId = config.taskId,
                taskName = config.displayName,
                modelVersion = config.modelVersion,
                flightTitle = flightTitle,
                flightGeneration = flightGeneration,
                startedUtc = startedUtc,
                updatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                status = complete ? "已结束" : "运行中",
                endReason = reason,
                eventLogPath = eventLogPath,
                flightReportPath = flightSession != null ? flightSession.ReportPath : string.Empty,
                recordedActionCount = recordedActionCount,
                rejectedCount = rejectedCount,
                outOfSequenceCount = outOfSequenceCount,
                completedRequired = completedRequired,
                requiredCount = requiredCount,
                predictedElapsedS = predictedElapsedS,
                actualElapsedS = actualElapsedS,
                trialScore = TrialScore,
                steps = new GomsAssessmentStepReport[steps.Count],
                pitchSamplesPath = PitchSamplesPath,
                pitchTrials = pitchTrials.ToArray(),
                pitchActualElapsedS = PitchActualElapsedS,
                pitchPredictedElapsedS = PitchPredictedElapsedS
            };
            for (int i = 0; i < steps.Count; i++)
            {
                GomsAssessmentStepState state = steps[i];
                result.steps[i] = new GomsAssessmentStepReport
                {
                    id = state.Config.id,
                    label = state.Config.label,
                    action = state.Config.action,
                    operators = state.Config.operators,
                    required = state.Config.required,
                    predictedTimeS = state.Config.predictedTimeS,
                    completed = state.Completed,
                    rejected = state.Rejected,
                    outOfSequence = state.OutOfSequence,
                    actualTimeS = state.ActualTimeS,
                    source = state.Source,
                    message = state.Message
                };
            }
            try
            {
                File.WriteAllText(reportPath, JsonUtility.ToJson(result, true), new UTF8Encoding(false));
                reportDirty = false;
                nextReportWriteTime = Time.unscaledTime + 2f;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("GOMS report could not be saved: " + exception.Message, this);
            }
        }

        private void WriteEvent(GomsObservedAction observed)
        {
            if (eventWriter == null) return;
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"time_s\":{0:R},\"action\":\"{1}\",\"source\":\"{2}\",\"accepted\":{3},\"code\":{4},\"message\":\"{5}\"}}",
                observed.TimeS - sessionStartTime,
                Escape(observed.Action), Escape(observed.Source), observed.Accepted ? "true" : "false",
                observed.ResultCode, Escape(observed.Message));
            try { eventWriter.WriteLine(json); }
            catch (Exception exception) when (exception is IOException || exception is ObjectDisposedException)
            {
                try { eventWriter.Dispose(); } catch (IOException) { }
                eventWriter = null;
                Debug.LogWarning("GOMS event output disabled: " + exception.Message, this);
            }
        }

        private void CloseWriter()
        {
            ClosePitchWriter();
            if (eventWriter == null) return;
            try { eventWriter.Dispose(); }
            catch (IOException) { }
            eventWriter = null;
        }

        private static string Escape(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        private static GomsAssessmentConfig CreateDefaultConfig()
        {
            return new GomsAssessmentConfig
            {
                steps = new[]
                {
                    Step("engine", "启动发动机", "engine.start", "SWITCH + R1 + R2 + V_c", 1.55f, false),
                    Step("avionics", "启用/检查航电", "avionics.toggle", "M_psy + ES + B_s + R1 + R2 + V_c", 0.85f, false),
                    Step("gear", "起飞后收起落架", "gear.up", "M_psy + ES + V_c + cogn_cycle + B_s + R1 + R2 + H_s + V_c", 1.25f, false),
                    Step("target", "选择并锁定目标", "target.select", "ES + B_s + V_c + B_s + R1 + R2", 1.15f, true),
                    Step("weapon", "选择武器", "weapon.select", "M_psy + ES + B_s + R1 + R2 + V_c", 0.75f, true),
                    Step("arm", "设置武器保险", "weapon.master_arm", "M_psy + B_s + R1 + R2 + V_c", 0.65f, true),
                    Step("release", "请求武器释放", "weapon.release", "ES + V_c + B_s + R1 + R2", 0.60f, true)
                }
            };
        }

        private static GomsAssessmentStepConfig Step(string id, string label, string action, string operators, float time, bool required)
        {
            return new GomsAssessmentStepConfig
            {
                id = id,
                label = label,
                action = action,
                operators = operators,
                predictedTimeS = time,
                required = required
            };
        }
    }
}
