using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Integration;
using FlightSim.Platform.Unity;
using FlightSim.Platform.Unity.Controls;
using UnityEngine;

namespace FlightSim.Platform.Assessment
{
    // Trial times are wall-clock cue-to-stable times. The Fitts operator includes
    // perception, corrections, aircraft response and dwell; do not add them again.
    public sealed partial class GomsRealtimeAssessment
    {
        private readonly List<PitchTrialResult> pitchTrials = new List<PitchTrialResult>();
        private PitchAcquisitionTrial pitchTrial = new PitchAcquisitionTrial();
        private StreamWriter pitchWriter;
        private string pendingPitchCue;
        private PilotInputRouter pitchInputRouter;
        private string pitchProfileAtStart;
        private bool pitchHardwareAtStart;
        private bool pitchResultRecorded;
        private bool preparingPitchTrial;
        private string pitchPreparationId = string.Empty;
        private string pitchPreparedProfile;
        private string pitchPreparedBaselineJson;
        private double lastPitchSnapshotTimeS;
        private double lastPitchSimulationTimeS;
        private double pitchClockOffsetS;
        private string pitchSamplesPath = string.Empty;
        private string pitchStatusMessage = "F11：俯仰目标试验。请先进入手动空中飞行。";

        public PitchAcquisitionTrial PitchTrial => pitchTrial;
        public IReadOnlyList<PitchTrialResult> PitchTrials => pitchTrials;
        public string PitchStatusMessage => pitchStatusMessage;
        public string PitchSamplesPath => pitchSamplesPath;
        public bool IsPitchPrepared => host != null && host.IsExperimentPrepared;
        public bool IsPitchExperimentFrozen => host != null && host.IsExperimentFrozen;
        public bool CanPreparePitchTrial => !pitchTrial.IsActive && config?.pitchAcquisition != null
            && config.pitchAcquisition.enabled && host != null && !host.IsSessionPaused
            && (flightSession == null || flightSession.Screen == FlightScreen.Flying);
        public bool CanStartPitchTrial => !pitchTrial.IsActive && reportSessionOpen && pitchWriter != null
            && TryPitchReadiness(out _);
        public string PitchPreparationMessage
        {
            get
            {
                if (pitchTrial.IsActive) return "试验进行中，实验油门固定在基线值。";
                return TryPitchReadiness(out string reason) ? "已就绪：飞机冻结，点击开始将同时放行并计时。" : reason;
            }
        }
        public double PitchActualElapsedS { get; private set; }
        public double PitchPredictedElapsedS { get; private set; }

        public bool PreparePitchTrial()
        {
            if (!CanPreparePitchTrial) return PitchStartRejected("请进入飞行并结束当前试验后，再复位准备。");
            FlightExperimentBaseline baseline = config.pitchAcquisition.baseline;
            if (baseline == null || !baseline.TryValidate(out _))
                return PitchStartRejected("实验基线配置无效，请检查 pitchAcquisition.baseline。");
            preparingPitchTrial = true;
            try
            {
                // Entering experiment mode archives the old flight once. Further
                // preparations rebuild only the aircraft, retaining this batch.
                CommandResult result = flightSession != null
                    ? flightSession.EnterPitchExperiment(baseline)
                    : host.PrepareExperiment(baseline);
                if (!result.Accepted) return PitchStartRejected(result.Message);
                if (!reportSessionOpen) ResetSession();
                pitchInputRouter = host.GetComponent<PilotInputRouter>();
                pitchPreparationId = Guid.NewGuid().ToString("N");
                pitchPreparedBaselineJson = JsonUtility.ToJson(host.PreparedExperimentBaseline);
                pitchPreparedProfile = CurrentPitchProfile();
                hasControlSample = false;
                hasEngineState = false;
                ObserveEngineState(host.LatestSnapshot, false);
                pitchStatusMessage = "已恢复固定基线并冻结。请将操纵杆回中、油门匹配基线，然后开始。";
                WriteEvent(new GomsObservedAction("pitch.prepare", "pitch-trial", true, 0,
                    "固定基线准备 " + pitchPreparationId, Time.unscaledTime));
                reportDirty = true;
                SaveReport(false, string.Empty);
                return true;
            }
            finally { preparingPitchTrial = false; }
        }

        private bool TryPitchReadiness(out string reason)
        {
            reason = "请先点击“复位并准备”，进入固定基线实验。";
            if (config?.pitchAcquisition == null || !config.pitchAcquisition.enabled) { reason = "俯仰实验未启用。"; return false; }
            if (host == null || !host.IsExperimentPrepared) return false;
            if (Time.timeScale != 1f) { reason = "请使用正常仿真速度（timeScale=1）。"; return false; }
            if (config.pitchAcquisition.baseline == null
                || JsonUtility.ToJson(config.pitchAcquisition.baseline) != pitchPreparedBaselineJson
                || CurrentPitchProfile() != pitchPreparedProfile)
            { reason = "基线、设备或显示设置发生变化，请重新复位准备。"; return false; }
            if (IsPitchMouseCaptured()) { reason = "请退出占用鼠标飞行输入的显示器或自由视角。"; return false; }
            return host.TryGetExperimentReadiness(out reason);
        }

        public static double PitchRateDegPerS(AircraftFastState state)
        {
            // FRD angular velocity q is only equal to Euler pitch rate at zero roll.
            return (state.BodyAngularVelocityYRadps * Math.Cos(state.RollRad)
                - state.BodyAngularVelocityZRadps * Math.Sin(state.RollRad)) * 180.0 / Math.PI;
        }

        public bool StartPitchTrial(float targetPitchDeg, float toleranceDeg)
        {
            if (pitchTrial.IsActive) return PitchStartRejected("已有试验进行中，请先结束当前试验。");
            if (config?.pitchAcquisition == null || !config.pitchAcquisition.enabled)
                return PitchStartRejected("配置中未启用俯仰目标评估。");
            if (!reportSessionOpen || pitchWriter == null)
                return PitchStartRejected("试验记录未打开，请先进入飞行或重置评估。");
            if (host == null || !host.HasLatestSnapshot)
                return PitchStartRejected("尚无飞行状态数据。");
            if (!TryPitchReadiness(out string readiness)) return PitchStartRejected(readiness);
            if (host.IsSessionPaused || (flightSession != null && flightSession.Screen != FlightScreen.Flying))
                return PitchStartRejected("请先恢复飞行，再开始试验。");
            if (Time.timeScale != 1f) return PitchStartRejected("请使用正常仿真速度（timeScale=1）。");
            AircraftSnapshot snapshot = host.LatestSnapshot;
            if (IsPitchAutomated(snapshot)) return PitchStartRejected("请关闭任务 AI 和自动驾驶，以手动方式完成试验。");
            if (snapshot.Systems.LandingGear.WeightOnWheels)
                return PitchStartRejected("请在空中稳定飞行后开始试验。");

            // Copy configuration so changing UI fields cannot move an active target.
            PitchAcquisitionConfig trialConfig = JsonUtility.FromJson<PitchAcquisitionConfig>(
                JsonUtility.ToJson(config.pitchAcquisition));
            trialConfig.targetPitchDeg = targetPitchDeg;
            trialConfig.toleranceDeg = toleranceDeg;
            pitchInputRouter = host.GetComponent<PilotInputRouter>();
            if (IsPitchMouseCaptured()) return PitchStartRejected("鼠标飞行输入正被视角或显示器占用，请退出后再开始。");
            pitchProfileAtStart = CurrentPitchProfile();
            pitchHardwareAtStart = PitchHardwareConnected();
            double now = Time.realtimeSinceStartupAsDouble;
            if (!pitchTrial.Start(trialConfig, (float)(snapshot.Fast.PitchRad * 180.0 / Math.PI),
                (float)PitchRateDegPerS(snapshot.Fast), (float)snapshot.Fast.TrueAirspeedMps, now))
                return PitchStartRejected(pitchTrial.LastError);

            CommandResult released = host.ReleasePreparedExperiment();
            if (!released.Accepted)
            {
                pitchTrial.Abort(now, released.Message);
                return PitchStartRejected(released.Message);
            }

            PitchTrialResult result = pitchTrial.Result;
            result.manualControl = host.IsLocalPilotInputEnabled;
            result.inputSource = result.manualControl ? "human" : "programmatic";
            result.preparedStart = true;
            result.preparationId = pitchPreparationId;
            result.baselineJson = pitchPreparedBaselineJson;
            result.inputProfileJson = pitchProfileAtStart;
            result.initialAltitudeM = (float)snapshot.Fast.MeanSeaLevelAltitudeM;
            result.initialRollDeg = (float)(snapshot.Fast.RollRad * 180.0 / Math.PI);
            result.initialThrottle = (float)host.LatestPilotControlInput.ThrottleNormalized;
            result.simulationStartTimeS = snapshot.Fast.SimulationTimeS;
            result.startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            pitchTrials.Add(result);
            pitchResultRecorded = false;
            lastPitchSnapshotTimeS = now;
            lastPitchSimulationTimeS = snapshot.Fast.SimulationTimeS;
            pitchClockOffsetS = now - snapshot.Fast.SimulationTimeS;
            pitchStatusMessage = "目标已出现：拉杆/推杆进入目标带，并保持姿态稳定。";
            WritePitchSample(snapshot, now, "cue");
            reportDirty = true;
            // Let the same GUI event display the new target before doing report I/O.
            return pitchTrial.IsActive;
        }

        private bool PitchStartRejected(string reason)
        {
            pitchStatusMessage = reason;
            return false;
        }

        public void AbortPitchTrial(string reason)
        {
            if (!pitchTrial.IsActive) return;
            pitchTrial.Abort(Time.realtimeSinceStartupAsDouble, reason);
            RecordPitchOutcome();
        }

        private bool IsPitchAutomated(AircraftSnapshot snapshot)
        {
            return host != null && (host.IsPlayerAutomationEnabled || snapshot.Systems.FlightControls.AutopilotEngaged);
        }

        private string CurrentPitchProfile()
        {
            return JsonUtility.ToJson(new PitchInputContext
            {
                mode = pitchInputRouter == null ? "legacy-keyboard-mouse" : pitchInputRouter.Profile?.Mode.ToString(),
                stickConnected = PitchHardwareConnected(),
                mouseFlight = pitchInputRouter == null || pitchInputRouter.UseMouseFlight,
                screenWidth = Screen.width,
                screenHeight = Screen.height,
                displayUnitsPerDegree = config.pitchAcquisition.pixelsPerDegree,
                preparedProtocolVersion = host.IsInExperiment ? 1 : 0,
                experimentBaseline = host.IsInExperiment ? host.PreparedExperimentBaseline : null,
                profile = pitchInputRouter?.Profile
            });
        }

        private bool PitchHardwareConnected()
        {
            return pitchInputRouter != null && pitchInputRouter.HardwareEnabled && pitchInputRouter.StickConnected;
        }

        private bool IsPitchMouseCaptured()
        {
            bool mouseFlight = pitchInputRouter == null || pitchInputRouter.UseMouseFlight;
            if (!mouseFlight) return false;
            FlightCameraRig camera = FindObjectOfType<FlightCameraRig>();
            return host.IsDisplayInputCaptured || (camera != null && camera.Mode == FlightCameraMode.Free);
        }

        private void UpdatePitchTrial()
        {
            FlushPitchCue();
            if (!pitchTrial.IsActive) return;
            if (host == null || !host.HasLatestSnapshot) { AbortPitchTrial("飞行数据源不可用"); return; }
            if (host.IsSessionPaused || Time.timeScale != 1f) { AbortPitchTrial("试验被暂停或改变仿真速度"); return; }
            if (IsPitchAutomated(host.LatestSnapshot)) { AbortPitchTrial("自动驾驶或任务 AI 接管"); return; }
            if (IsPitchMouseCaptured()) { AbortPitchTrial("鼠标飞行输入被视角或显示器占用"); return; }
            if (CurrentPitchProfile() != pitchProfileAtStart || PitchHardwareConnected() != pitchHardwareAtStart)
            { AbortPitchTrial("控制配置或操纵杆连接状态发生变化"); return; }
            if (Time.realtimeSinceStartupAsDouble - lastPitchSnapshotTimeS > pitchTrial.Result.maxSampleGapS)
                AbortPitchTrial("飞行采样中断，无法确认连续稳定状态");
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) AbortPitchTrial("窗口失去焦点");
        }

        private void OnPitchSimulationChanged(FlightSimulationService service)
        {
            if (preparingPitchTrial) return;
            AbortPitchTrial("飞行场景重新加载");
            pitchPreparedProfile = null;
        }

        private void SamplePitchTrial(AircraftSnapshot snapshot)
        {
            if (!pitchTrial.IsActive) return;
            UpdatePitchTrial();
            if (!pitchTrial.IsActive) return;
            double now = Time.realtimeSinceStartupAsDouble;
            double simTime = snapshot.Fast.SimulationTimeS;
            if (simTime <= lastPitchSimulationTimeS)
            { AbortPitchTrial("仿真时间重置或未推进"); return; }
            if (snapshot.Systems.LandingGear.WeightOnWheels)
            { AbortPitchTrial("试验中飞机接地"); return; }
            if (Math.Abs(now - simTime - pitchClockOffsetS) > pitchTrial.Result.maxSampleGapS)
            { AbortPitchTrial("仿真时钟与实际时间偏差过大，请降低负载后重试"); return; }
            lastPitchSnapshotTimeS = now;
            lastPitchSimulationTimeS = simTime;
            pitchTrial.Sample(now, (float)(snapshot.Fast.PitchRad * 180.0 / Math.PI),
                (float)PitchRateDegPerS(snapshot.Fast), (float)snapshot.Fast.TrueAirspeedMps,
                (float)host.LatestPilotControlInput.PitchNormalized);
            WritePitchSample(snapshot, now, "sample");
            reportDirty = true;
            if (!pitchTrial.IsActive) RecordPitchOutcome();
        }

        private void RecordPitchOutcome()
        {
            if (pitchResultRecorded || pitchTrial.Result == null) return;
            pitchResultRecorded = true;
            host?.FinishExperimentTrial();
            // An immediate abort/reprepare can happen before the next Update.
            // Commit this cue before a subsequent trial can replace it.
            FlushPitchCue();
            PitchTrialResult result = pitchTrial.Result;
            result.completedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            bool completed = result.status == "completed" && result.validForCalibration;
            pitchStatusMessage = completed
                ? $"完成：实际 {result.elapsedS:0.00}s，预测 {result.predictedTimeS:0.00}s。已冻结，请复位准备下一次。"
                : "试验结束：" + result.reason;
            var action = new GomsObservedAction("pitch.acquire." + result.status, "pitch-trial", completed,
                completed ? 0 : 1, pitchStatusMessage, Time.unscaledTime);
            lastAction = action;
            hasLastAction = true;
            WriteEvent(action);
            if (completed)
            {
                PitchActualElapsedS += result.elapsedS;
                PitchPredictedElapsedS += result.predictedTimeS;
                // This operator spans the entire closed loop, represented only in the
                // Interaction lane (no invented hand/perception phase split).
                var entry = new GomsTimelineEntry { StepId = "pitch-" + result.trialId,
                    Label = $"俯仰 {result.targetPitchDeg:0.#}° ±{result.toleranceDeg:0.#}°",
                    StartS = predictedElapsedS, EndS = predictedElapsedS + result.predictedTimeS };
                timeline.Add(entry);
                predictedElapsedS += result.predictedTimeS;
                actualElapsedS += (float)result.elapsedS;
                previousAcceptedTime = Time.unscaledTime;
                recordedActionCount++;
            }
            reportDirty = true;
            SaveReport(false, string.Empty);
        }

        private void ResetPitchTrials()
        {
            pitchTrials.Clear();
            pitchTrial = new PitchAcquisitionTrial();
            pitchResultRecorded = false;
            PitchActualElapsedS = 0;
            PitchPredictedElapsedS = 0;
            pitchPreparationId = string.Empty;
            pitchPreparedProfile = null;
            pitchPreparedBaselineJson = null;
            pitchStatusMessage = "F11：俯仰目标试验。请先进入手动空中飞行。";
        }

        private void OpenPitchWriter(string directory, string stem)
        {
            pitchSamplesPath = Path.Combine(directory, stem + "-pitch-samples.ndjson");
            pitchWriter = new StreamWriter(pitchSamplesPath, false, new UTF8Encoding(false)) { AutoFlush = true };
        }

        private void WritePitchSample(AircraftSnapshot snapshot, double now, string sampleType)
        {
            if (pitchWriter == null || pitchTrial.Result == null) return;
            bool rawAvailable = pitchHardwareAtStart && pitchInputRouter != null
                && pitchInputRouter.TryReadRaw(FlightAxis.Pitch, out _);
            float raw = 0;
            if (rawAvailable) pitchInputRouter.TryReadRaw(FlightAxis.Pitch, out raw);
            var sample = new PitchTelemetrySample
            {
                trialId = pitchTrial.Result.trialId, sampleType = sampleType,
                wallTimeS = now, elapsedS = now - pitchTrial.Result.startedTimeS,
                simulationTimeS = snapshot.Fast.SimulationTimeS,
                pitchDeg = snapshot.Fast.PitchRad * 180.0 / Math.PI,
                pitchRateDegPerS = PitchRateDegPerS(snapshot.Fast),
                rollDeg = snapshot.Fast.RollRad * 180.0 / Math.PI,
                airspeedMps = snapshot.Fast.TrueAirspeedMps,
                altitudeM = snapshot.Fast.MeanSeaLevelAltitudeM,
                rawStickAvailable = rawAvailable, rawStickPitch = raw,
                inputPitch = host.LatestPilotControlInput.PitchNormalized,
                inputThrottle = host.LatestPilotControlInput.ThrottleNormalized,
                rawMouseY = host.LatestRawMouseY,
                appliedPitchCommand = snapshot.Systems.FlightControls.PitchCommandNormalized,
                dwellProgressS = pitchTrial.DwellProgressS
            };
            string json = JsonUtility.ToJson(sample);
            if (sampleType == "cue") { pendingPitchCue = json; return; }
            WritePitchJson(json);
        }

        private void FlushPitchCue()
        {
            if (pendingPitchCue == null) return;
            string cue = pendingPitchCue;
            pendingPitchCue = null;
            WritePitchJson(cue);
        }

        private void WritePitchJson(string json)
        {
            try { pitchWriter?.WriteLine(json); }
            catch (Exception exception) when (exception is IOException || exception is ObjectDisposedException)
            {
                string reason = "试验轨迹写入失败：" + exception.Message;
                if (pitchTrial.IsActive) pitchTrial.Abort(Time.realtimeSinceStartupAsDouble, reason);
                else { pitchTrial.Result.status = "aborted"; pitchTrial.Result.reason = reason; }
                pitchTrial.Result.validForCalibration = false;
                RecordPitchOutcome();
                reportDirty = true;
                SaveReport(false, string.Empty);
            }
        }

        private void ClosePitchWriter()
        {
            FlushPitchCue();
            if (pitchWriter == null) return;
            try { pitchWriter.Dispose(); }
            catch (IOException) { }
            pitchWriter = null;
        }

        [Serializable]
        private sealed class PitchTelemetrySample
        {
            public string trialId, sampleType;
            public double wallTimeS, elapsedS, simulationTimeS, pitchDeg, pitchRateDegPerS;
            public double rollDeg, airspeedMps, altitudeM, inputPitch, inputThrottle, appliedPitchCommand;
            public float rawStickPitch, rawMouseY;
            public bool rawStickAvailable;
            public double dwellProgressS;
        }

        [Serializable]
        private sealed class PitchInputContext
        {
            public string mode;
            public bool stickConnected, mouseFlight;
            public int screenWidth, screenHeight;
            public float displayUnitsPerDegree;
            public int preparedProtocolVersion;
            public FlightExperimentBaseline experimentBaseline;
            public PilotControlProfile profile;
        }
    }
}
