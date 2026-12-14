using System;
using System.Collections.Generic;

namespace FlightSim.Platform.Assessment
{
    [Serializable]
    public sealed class GomsAssessmentConfig
    {
        public int schemaVersion = 2;
        public string taskId = "basic-engagement";
        public string displayName = "基础任务评估（试运行）";
        public string modelVersion = "0.4-prepared-pitch-acquisition";
        public GomsAssessmentStepConfig[] steps = Array.Empty<GomsAssessmentStepConfig>();
        public PitchAcquisitionConfig pitchAcquisition = new PitchAcquisitionConfig();
    }

    [Serializable]
    public sealed class GomsAssessmentStepConfig
    {
        public string id = string.Empty;
        public string label = string.Empty;
        public string action = string.Empty;
        public string operators = string.Empty;
        public float predictedTimeS = 0.5f;
        public bool required = true;
    }

    [Serializable]
    public sealed class GomsAssessmentReport
    {
        public int schemaVersion;
        public string taskId, taskName, modelVersion, flightTitle;
        public int flightGeneration;
        public string startedUtc, updatedUtc, status, endReason;
        public string eventLogPath, flightReportPath;
        public int recordedActionCount, rejectedCount, outOfSequenceCount;
        public int completedRequired, requiredCount;
        public float predictedElapsedS, actualElapsedS, trialScore;
        public GomsAssessmentStepReport[] steps;
        public string pitchSamplesPath;
        public PitchTrialResult[] pitchTrials;
        public double pitchActualElapsedS, pitchPredictedElapsedS;
    }

    [Serializable]
    public sealed class GomsAssessmentStepReport
    {
        public string id, label, action, operators;
        public bool required, completed, rejected, outOfSequence;
        public float predictedTimeS, actualTimeS;
        public string source, message;
    }

    public sealed class GomsAssessmentStepState
    {
        public GomsAssessmentStepConfig Config;
        public bool Completed;
        public bool Rejected;
        public bool OutOfSequence;
        public float ActualTimeS;
        public string Source = string.Empty;
        public string Message = string.Empty;
    }

    public sealed class GomsTimelineEntry
    {
        public string StepId = string.Empty;
        public string Label = string.Empty;
        public float StartS;
        public float EndS;
        public readonly List<GomsTimelineSegment> Segments = new List<GomsTimelineSegment>();
    }

    public sealed class GomsTimelineSegment
    {
        public string Phase = string.Empty;
        public string Label = string.Empty;
        public float StartS;
        public float EndS;
    }

    public readonly struct GomsObservedAction
    {
        public readonly string Action;
        public readonly string Source;
        public readonly bool Accepted;
        public readonly int ResultCode;
        public readonly string Message;
        public readonly float TimeS;

        public GomsObservedAction(string action, string source, bool accepted, int resultCode, string message, float timeS)
        {
            Action = action ?? string.Empty;
            Source = source ?? string.Empty;
            Accepted = accepted;
            ResultCode = resultCode;
            Message = message ?? string.Empty;
            TimeS = timeS;
        }
    }
}
