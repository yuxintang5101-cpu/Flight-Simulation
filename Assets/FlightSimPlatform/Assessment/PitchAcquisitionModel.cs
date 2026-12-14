using System;
using FlightSim.Platform.Unity;

namespace FlightSim.Platform.Assessment
{
    [Serializable]
    public sealed class PitchAcquisitionConfig
    {
        public bool enabled = true;
        public float targetPitchDeg = 10f;
        public float toleranceDeg = 1f;
        public float rateToleranceDegPerS = 1f;
        public float dwellTimeS = 0.75f;
        public float timeoutS = 45f;
        public float maxSampleGapS = 0.25f;
        public float fittsASeconds = 0.2f;
        public float fittsBSecondsPerBit = 0.5f;
        public bool coefficientsCalibrated;
        public float pixelsPerDegree = 9.2f;
        public string participantId = "pilot-01";
        public string conditionId = "baseline";
        public FlightExperimentBaseline baseline = new FlightExperimentBaseline();
    }

    /// <summary>
    /// One cued, manually controlled target acquisition. elapsedS includes reaction,
    /// aircraft response, corrections, and the required dwell. Uncalibrated Fitts
    /// predictions are placeholders, not measured pilot performance.
    /// </summary>
    [Serializable]
    public sealed class PitchTrialResult
    {
        public int schemaVersion = 1;
        public string trialId, participantId, conditionId, direction, status, reason;
        public string startedUtc, completedUtc;
        public bool manualControl = true;
        public string inputSource = "human";
        public string inputProfileJson = "{}";
        public bool validForCalibration;
        public bool preparedStart;
        public string preparationId, baselineJson;
        public double startedTimeS, completedTimeS = -1d, elapsedS;
        public double firstEntryTimeS = -1d, firstEntryElapsedS = -1d;
        public double simulationStartTimeS;
        public float initialPitchDeg, initialPitchRateDegPerS, initialAirspeedMps;
        public float initialAltitudeM, initialRollDeg, initialThrottle;
        public float targetPitchDeg, toleranceDeg, rateToleranceDegPerS;
        public float dwellTimeS, timeoutS, maxSampleGapS;
        public float amplitudeDeg, indexOfDifficulty, predictedTimeS;
        public float fittsASeconds, fittsBSecondsPerBit, pixelsPerDegree;
        public bool coefficientsCalibrated;
        public int sampleCount, bandExitCount;
        public float lastPitchDeg, lastPitchRateDegPerS, lastAirspeedMps, lastPitchInput;
        public float overshootDeg;
    }

    /// <summary>
    /// Pure C# state machine. All times must use the same monotonic, unscaled clock.
    /// Completion requires observed angle AND angular-rate stability throughout
    /// dwell. Samples cannot establish what happened during an unobserved gap.
    /// </summary>
    public sealed class PitchAcquisitionTrial
    {
        private PitchAcquisitionConfig config;
        private double lastSampleTimeS;
        private double stableSinceS = -1d;
        private bool previousAngleInBand;
        private int directionSign;

        public bool IsActive { get; private set; }
        public PitchTrialResult Result { get; private set; }
        public string LastError { get; private set; } = string.Empty;
        public double DwellProgressS { get; private set; }

        public static bool TryValidate(PitchAcquisitionConfig value, out string error)
        {
            error = string.Empty;
            if (value == null) error = "俯仰试验配置为空。";
            else if (!Finite(value.targetPitchDeg) || Math.Abs(value.targetPitchDeg) > 90f)
                error = "目标俯仰角必须是 -90° 到 90° 之间的有限数。";
            else if (!Positive(value.toleranceDeg)) error = "角度容差必须大于 0。";
            else if (!Finite(value.rateToleranceDegPerS) || value.rateToleranceDegPerS < 0f)
                error = "角速度容差必须为非负有限数。";
            else if (!Positive(value.dwellTimeS)) error = "稳定保持时间必须大于 0。";
            else if (!Positive(value.timeoutS) || value.timeoutS <= value.dwellTimeS)
                error = "超时时间必须大于稳定保持时间。";
            else if (!Positive(value.maxSampleGapS)) error = "最大采样间隔必须大于 0。";
            else if (!Finite(value.fittsASeconds) || !Positive(value.fittsBSecondsPerBit))
                error = "费茨截距必须有限，斜率必须大于 0。";
            else if (!Positive(value.pixelsPerDegree)) error = "像素/角度比例必须大于 0。";
            else if (string.IsNullOrWhiteSpace(value.participantId)) error = "参与者编号不能为空。";
            else if (string.IsNullOrWhiteSpace(value.conditionId)) error = "实验条件编号不能为空。";
            return error.Length == 0;
        }

        /// <summary>Shannon difficulty with full target width W = 2 * toleranceDeg.</summary>
        public static float IndexOfDifficulty(float amplitudeDeg, float toleranceDeg)
        {
            if (!Finite(amplitudeDeg) || amplitudeDeg < 0f || !Positive(toleranceDeg))
                throw new ArgumentOutOfRangeException(nameof(amplitudeDeg), "Amplitude must be finite/nonnegative and tolerance finite/positive.");
            return (float)(Math.Log(1d + amplitudeDeg / (2d * toleranceDeg)) / Math.Log(2d));
        }

        public static float Predict(float amplitudeDeg, float toleranceDeg, float aSeconds, float bSecondsPerBit)
        {
            if (!Finite(aSeconds) || !Positive(bSecondsPerBit))
                throw new ArgumentOutOfRangeException(nameof(bSecondsPerBit), "Fitts coefficients must be finite and slope positive.");
            double prediction = aSeconds + bSecondsPerBit * (double)IndexOfDifficulty(amplitudeDeg, toleranceDeg);
            if (!Finite(prediction) || prediction <= 0d || prediction > float.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(aSeconds), "The predicted duration for this trial must be finite and positive.");
            return (float)prediction;
        }

        /// <summary>Returns false with LastError for invalid configuration/state, preserving any current trial.</summary>
        public bool Start(PitchAcquisitionConfig value, float initialPitchDeg, float initialPitchRateDegPerS,
            float initialAirspeedMps, double timeS)
        {
            LastError = string.Empty;
            if (IsActive) return Reject("当前俯仰试验尚未结束。");
            if (!TryValidate(value, out string error)) return Reject(error);
            if (!value.enabled) return Reject("俯仰目标获取试验已禁用。");
            if (!Finite(timeS) || timeS < 0d || !Finite(initialPitchDeg) || Math.Abs(initialPitchDeg) > 90f ||
                !Finite(initialPitchRateDegPerS) || !Finite(initialAirspeedMps) || initialAirspeedMps < 0f)
                return Reject("初始姿态、角速度、空速或时钟无效。");
            if (Math.Abs(initialPitchDeg - value.targetPitchDeg) <= value.toleranceDeg)
                return Reject("初始姿态已在目标角度带内，请改变目标或初始姿态。");

            float amplitude = Math.Abs(value.targetPitchDeg - initialPitchDeg);
            float prediction;
            try { prediction = Predict(amplitude, value.toleranceDeg, value.fittsASeconds, value.fittsBSecondsPerBit); }
            catch (ArgumentOutOfRangeException) { return Reject("当前幅度与容差下的费茨预测时间无效。"); }
            config = Copy(value);
            directionSign = value.targetPitchDeg > initialPitchDeg ? 1 : -1;
            Result = new PitchTrialResult
            {
                trialId = Guid.NewGuid().ToString("N"),
                participantId = config.participantId,
                conditionId = config.conditionId,
                direction = directionSign > 0 ? "up" : "down",
                status = "running",
                reason = string.Empty,
                startedUtc = DateTime.UtcNow.ToString("O"),
                completedUtc = string.Empty,
                startedTimeS = timeS,
                initialPitchDeg = initialPitchDeg,
                initialPitchRateDegPerS = initialPitchRateDegPerS,
                initialAirspeedMps = initialAirspeedMps,
                targetPitchDeg = config.targetPitchDeg,
                toleranceDeg = config.toleranceDeg,
                rateToleranceDegPerS = config.rateToleranceDegPerS,
                dwellTimeS = config.dwellTimeS,
                timeoutS = config.timeoutS,
                maxSampleGapS = config.maxSampleGapS,
                amplitudeDeg = amplitude,
                indexOfDifficulty = IndexOfDifficulty(amplitude, config.toleranceDeg),
                predictedTimeS = prediction,
                fittsASeconds = config.fittsASeconds,
                fittsBSecondsPerBit = config.fittsBSecondsPerBit,
                coefficientsCalibrated = config.coefficientsCalibrated,
                pixelsPerDegree = config.pixelsPerDegree,
                lastPitchDeg = initialPitchDeg,
                lastPitchRateDegPerS = initialPitchRateDegPerS,
                lastAirspeedMps = initialAirspeedMps
            };
            stableSinceS = -1d;
            previousAngleInBand = false;
            DwellProgressS = 0d;
            lastSampleTimeS = timeS;
            IsActive = true;
            return true;
        }

        /// <summary>Returns true only on the sample that successfully completes acquisition.</summary>
        public bool Sample(double timeS, float pitchDeg, float rateDegPerS, float airspeedMps, float pitchInput)
        {
            if (!IsActive) return false;
            if (!Finite(timeS) || timeS <= lastSampleTimeS)
            {
                LastError = "采样时间必须有限且严格递增。";
                Finish(lastSampleTimeS, "aborted", "invalid_sample_time");
                return false;
            }
            if (!Finite(pitchDeg) || Math.Abs(pitchDeg) > 90f || !Finite(rateDegPerS) ||
                !Finite(airspeedMps) || airspeedMps < 0f || !Finite(pitchInput))
            {
                LastError = "姿态、角速度、空速或操纵杆采样无效。";
                Finish(timeS, "aborted", "invalid_sample_state");
                return false;
            }

            double gap = timeS - lastSampleTimeS;
            lastSampleTimeS = timeS;
            Result.sampleCount++;
            Result.elapsedS = timeS - Result.startedTimeS;
            Result.lastPitchDeg = pitchDeg;
            Result.lastPitchRateDegPerS = rateDegPerS;
            Result.lastAirspeedMps = airspeedMps;
            Result.lastPitchInput = pitchInput;
            Result.overshootDeg = Math.Max(Result.overshootDeg, Math.Max(0f, directionSign * (pitchDeg - config.targetPitchDeg)));
            if (Result.elapsedS > config.timeoutS)
            {
                Finish(timeS, "timeout", "timeout");
                return false;
            }

            bool angleInBand = Math.Abs(pitchDeg - config.targetPitchDeg) <= config.toleranceDeg;
            if (angleInBand && Result.firstEntryTimeS < 0d)
            {
                Result.firstEntryTimeS = timeS;
                Result.firstEntryElapsedS = Result.elapsedS;
            }
            if (previousAngleInBand && !angleInBand) Result.bandExitCount++;
            previousAngleInBand = angleInBand;
            if (gap > config.maxSampleGapS)
            {
                stableSinceS = -1d;
                DwellProgressS = 0d;
            }
            bool stable = angleInBand && Math.Abs(rateDegPerS) <= config.rateToleranceDegPerS;
            if (stable)
            {
                if (stableSinceS < 0d) stableSinceS = timeS;
                DwellProgressS = timeS - stableSinceS;
                if (DwellProgressS + 1e-8d >= config.dwellTimeS)
                {
                    DwellProgressS = config.dwellTimeS;
                    Finish(timeS, "completed", "stable_target_acquired");
                    return true;
                }
            }
            else
            {
                stableSinceS = -1d;
                DwellProgressS = 0d;
            }
            if (Result.elapsedS >= config.timeoutS) Finish(timeS, "timeout", "timeout");
            return false;
        }

        public void Abort(double timeS, string reason)
        {
            if (!IsActive) return;
            if (!Finite(timeS) || timeS < lastSampleTimeS) timeS = lastSampleTimeS;
            Finish(timeS, "aborted", string.IsNullOrWhiteSpace(reason) ? "user_aborted" : reason);
        }

        private bool Reject(string error)
        {
            LastError = error;
            return false;
        }

        private void Finish(double timeS, string status, string reason)
        {
            Result.completedTimeS = timeS;
            Result.elapsedS = timeS - Result.startedTimeS;
            Result.completedUtc = DateTime.UtcNow.ToString("O");
            Result.status = status;
            Result.reason = reason;
            Result.validForCalibration = status == "completed" && Result.manualControl && Result.inputSource == "human";
            if (status != "completed") DwellProgressS = 0d;
            IsActive = false;
        }

        private static PitchAcquisitionConfig Copy(PitchAcquisitionConfig value)
        {
            return new PitchAcquisitionConfig
            {
                enabled = value.enabled,
                targetPitchDeg = value.targetPitchDeg,
                toleranceDeg = value.toleranceDeg,
                rateToleranceDegPerS = value.rateToleranceDegPerS,
                dwellTimeS = value.dwellTimeS,
                timeoutS = value.timeoutS,
                maxSampleGapS = value.maxSampleGapS,
                fittsASeconds = value.fittsASeconds,
                fittsBSecondsPerBit = value.fittsBSecondsPerBit,
                coefficientsCalibrated = value.coefficientsCalibrated,
                pixelsPerDegree = value.pixelsPerDegree,
                participantId = value.participantId,
                conditionId = value.conditionId,
                baseline = value.baseline?.Clone()
            };
        }

        private static bool Positive(float value) { return Finite(value) && value > 0f; }
        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    }
}
