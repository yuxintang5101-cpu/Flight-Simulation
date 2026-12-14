using System;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Core;
using FlightSim.Platform.Unity.Controls;
using UnityEngine;

namespace FlightSim.Platform.Unity
{
    public enum FlightExperimentPhase { None, Prepared, Running, Finished }

    public sealed partial class FlightSimulationHost
    {
        public const float ExperimentNeutralTolerance = 0.05f;
        public const float ExperimentThrottleTolerance = 0.03f;

        private FlightExperimentPhase experimentPhase;
        private FlightExperimentBaseline experimentBaseline;
        private int experimentReleaseFrame = -1;

        public FlightExperimentPhase ExperimentPhase => experimentPhase;
        public bool IsExperimentPrepared => experimentPhase == FlightExperimentPhase.Prepared;
        public bool IsExperimentActive => experimentPhase == FlightExperimentPhase.Running;
        public bool IsExperimentFrozen => experimentPhase == FlightExperimentPhase.Prepared || experimentPhase == FlightExperimentPhase.Finished;
        public bool IsInExperiment => experimentPhase != FlightExperimentPhase.None;
        // Callers cannot alter the baseline after it has been prepared.
        public FlightExperimentBaseline PreparedExperimentBaseline => experimentBaseline?.Clone();

        public CommandResult PrepareExperiment(FlightExperimentBaseline baseline)
        {
            if (baseline == null) return CommandResult.Rejected(3070, "缺少实验初始状态配置。");
            FlightExperimentBaseline frozenBaseline = baseline.Clone();
            if (!frozenBaseline.TryValidate(out string reason)) return CommandResult.Rejected(3071, reason);

            // Creating a fresh service also clears queued commands, actuator/engine histories,
            // flight-control filters, accumulated time, failures and fuel consumption.
            experimentBaseline = frozenBaseline;
            experimentPhase = FlightExperimentPhase.Prepared;
            experimentReleaseFrame = -1;
            enableMissionRuntime = false;
            loadedMission = null;
            playerAutomationEnabled = false;
            initialPreset = StartupPreset.Airborne;
            aircraftId = new AircraftId("VIPER-01");
            localAircraftId = aircraftId.Value;
            accumulatorS = 0.0;
            droppedSimulationTimeS = 0.0;
            throttleNormalized = (float)frozenBaseline.throttleNormalized;
            ResetPilotInputConditioner();
            CreateSimulationService();

            AircraftInitialCondition initial = frozenBaseline.ToInitialCondition();
            AircraftRegistration registration = AircraftRegistration.Create(aircraftId, true, in initial);
            if (!simulationService.AddAircraft(in registration))
            {
                // Retain the frozen phase if creation fails, so no invalid simulation can run.
                hasLatestSnapshot = false;
                return CommandResult.Rejected(3072, "无法创建实验飞机，请重新复位。");
            }
            SetExperimentNeutralInput();
            RefreshLatestSnapshot(true);
            requestedLandingGearDown = false;
            primarySystemsRequested = IsPrimarySystemPowerOn(in latestSnapshot.Systems);
            operationalAvionicsRequested = IsOperationalAvionicsOn(in latestSnapshot.Systems);
            MissionLoaded?.Invoke(null);
            return CommandResult.Success("飞机已复位并冻结。手柄回中、油门对齐后可开始试验。");
        }

        public CommandResult ReleasePreparedExperiment()
        {
            if (!TryGetExperimentReadiness(out string reason)) return CommandResult.Rejected(3073, reason);
            accumulatorS = 0.0;
            ResetPilotInputConditioner();
            SetExperimentNeutralInput();
            experimentReleaseFrame = Time.frameCount;
            experimentPhase = FlightExperimentPhase.Running;
            return CommandResult.Success("实验已开始，油门保持实验设定值。");
        }

        public void FinishExperimentTrial()
        {
            if (!IsExperimentActive) return;
            experimentPhase = FlightExperimentPhase.Finished;
            accumulatorS = 0.0;
            ResetPilotInputConditioner();
            SetExperimentNeutralInput();
        }

        public void ExitExperiment()
        {
            experimentPhase = FlightExperimentPhase.None;
            experimentBaseline = null;
            experimentReleaseFrame = -1;
            accumulatorS = 0.0;
            ResetPilotInputConditioner();
        }

        public bool TryGetExperimentReadiness(out string reason)
        {
            if (!IsExperimentPrepared || experimentBaseline == null || !hasLatestSnapshot)
                return ExperimentNotReady("请先点击“复位并准备”。", out reason);
            if (sessionPaused) return ExperimentNotReady("请先返回飞行画面，再开始试验。", out reason);
            if (!readLocalPilotInput) { reason = "就绪：程序输入控制。"; return true; }
            if (Input.GetKey(pitchDownKey) || Input.GetKey(pitchUpKey) || Input.GetKey(rollLeftKey) ||
                Input.GetKey(rollRightKey) || Input.GetKey(yawLeftKey) || Input.GetKey(yawRightKey) ||
                Input.GetKey(throttleUpKey) || Input.GetKey(throttleDownKey) || Input.GetKey(wheelBrakeKey) ||
                Input.GetKey(speedBrakeKey) || Input.GetKey(engineStartKey) || Input.GetKey(toggleLandingGearKey) ||
                Input.GetKey(togglePrimarySystemsKey))
                return ExperimentNotReady("请松开俯仰、滚转、方向、油门、刹车和系统控制键。", out reason);

            if (inputRouter != null)
            {
                if (inputRouter.IsListening || inputRouter.IsCalibrating)
                    return ExperimentNotReady("请先完成控制器绑定或校准。", out reason);
                if (inputRouter.Profile == null)
                    return ExperimentNotReady("控制器配置尚未就绪。", out reason);
                if (inputRouter.Profile.Mode == PilotInputMode.Hotas && !inputRouter.StickConnected)
                    return ExperimentNotReady("HOTAS 模式需要连接并绑定俯仰和滚转轴。", out reason);
                if (inputRouter.HardwareEnabled)
                {
                    if (!CheckExperimentAxis(FlightAxis.Pitch, false, out reason) ||
                        !CheckExperimentAxis(FlightAxis.Roll, false, out reason) ||
                        !CheckExperimentAxis(FlightAxis.Yaw, false, out reason) ||
                        !CheckExperimentAxis(FlightAxis.WheelBrake, true, out reason)) return false;
                    if (inputRouter.Held(PilotAction.YawLeft) || inputRouter.Held(PilotAction.YawRight) ||
                        inputRouter.Held(PilotAction.SpeedBrake) || inputRouter.Held(PilotAction.WheelBrake) ||
                        inputRouter.Held(PilotAction.EngineStart))
                        return ExperimentNotReady("请松开方向、刹车、减速板和启动按钮。", out reason);

                    bool hasThrottle = inputRouter.TryReadThrottle(out float throttle);
                    if (!hasThrottle && inputRouter.Profile.Mode == PilotInputMode.Hotas)
                        return ExperimentNotReady("请连接并绑定所选油门轴。", out reason);
                    if (hasThrottle)
                    {
                        if (!CheckExperimentThrottleBindings(out reason)) return false;
                        if (Math.Abs(throttle - experimentBaseline.throttleNormalized) > ExperimentThrottleTolerance)
                            return ExperimentNotReady($"请将油门调至 {experimentBaseline.throttleNormalized * 100:F0}%（当前 {throttle * 100:F0}%，允许 ±3%）。", out reason);
                    }
                }
            }
            reason = "已就绪：手柄回中，实验开始后油门固定。";
            return true;
        }

        private bool CheckExperimentAxis(FlightAxis axis, bool unipolar, out string reason)
        {
            AxisBinding binding = inputRouter.Profile.Axes[(int)axis];
            if (!binding.IsBound) { reason = ""; return true; }
            if (!ValidExperimentCalibration(binding, unipolar))
                return ExperimentNotReady("控制轴校准无效，请在控制设置中重新校准。", out reason);
            if (!inputRouter.TryReadAxis(axis, out float value))
                return ExperimentNotReady("已绑定控制轴离线或数据无效，请连接设备或切换键盘模式。", out reason);
            if (Mathf.Abs(value) > ExperimentNeutralTolerance)
                return ExperimentNotReady("请将摇杆和方向轴回中，并松开刹车。", out reason);
            reason = "";
            return true;
        }

        private bool CheckExperimentThrottleBindings(out string reason)
        {
            ThrottleSelection selection = inputRouter.Profile.Throttle;
            for (int index = (int)FlightAxis.LeftThrottle; index <= (int)FlightAxis.RightThrottle; index++)
            {
                if ((selection == ThrottleSelection.Left && index != (int)FlightAxis.LeftThrottle) ||
                    (selection == ThrottleSelection.Right && index != (int)FlightAxis.RightThrottle)) continue;
                AxisBinding binding = inputRouter.Profile.Axes[index];
                if (binding.IsBound && !ValidExperimentCalibration(binding, true))
                    return ExperimentNotReady("油门轴校准无效，请先重新校准。", out reason);
            }
            reason = "";
            return true;
        }

        private static bool ValidExperimentCalibration(AxisBinding binding, bool unipolar)
        {
            return binding != null && AxisBinding.IsFinite(binding.Minimum) && AxisBinding.IsFinite(binding.Maximum) &&
                   binding.Maximum - binding.Minimum >= 0.0001f && (unipolar ||
                   (AxisBinding.IsFinite(binding.Center) && binding.Center > binding.Minimum && binding.Center < binding.Maximum &&
                    AxisBinding.IsFinite(binding.DeadZone) && binding.DeadZone >= 0f && binding.DeadZone <= 0.45f &&
                    AxisBinding.IsFinite(binding.Exponent) && binding.Exponent >= 0.5f && binding.Exponent <= 3f));
        }

        private static bool ExperimentNotReady(string message, out string reason)
        {
            reason = message;
            return false;
        }

        private void SetExperimentNeutralInput()
        {
            if (experimentBaseline == null || simulationService == null) return;
            throttleNormalized = (float)experimentBaseline.throttleNormalized;
            latestPilotControlInput = PilotControlInput.Neutral;
            latestPilotControlInput.ThrottleNormalized = experimentBaseline.throttleNormalized;
            simulationService.SetLocalPilotInput(aircraftId, in latestPilotControlInput);
        }
    }
}
