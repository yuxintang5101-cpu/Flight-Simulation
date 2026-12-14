using System.IO;
using System.Reflection;
using System.Collections.Generic;
using FlightSim.Platform.Contracts;
using NUnit.Framework;
using UnityEngine;

namespace FlightSim.Platform.Assessment.Tests
{
    public sealed class GomsRealtimeAssessmentTests
    {
        private GameObject root;
        private GomsRealtimeAssessment assessment;
        private MethodInfo submit;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("GOMS Assessment Test");
            assessment = root.AddComponent<GomsRealtimeAssessment>();
            assessment.ResetSession();
            submit = typeof(GomsRealtimeAssessment).GetMethod(
                "OnPilotActionSubmitted",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(submit, Is.Not.Null);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
        }

        [Test]
        public void RequiredEngagementSequenceBuildsTimelineAndCompletesTask()
        {
            Accept("target.select");
            Accept("weapon.select");
            Accept("weapon.master_arm");
            Accept("weapon.release");

            Assert.That(assessment.CompletedRequired, Is.EqualTo(assessment.RequiredCount));
            Assert.That(assessment.CompletionRatio, Is.EqualTo(1f).Within(0.0001f));
            Assert.That(assessment.Timeline.Count, Is.EqualTo(4));
            Assert.That(assessment.Timeline[0].Segments.Count, Is.GreaterThan(0));
            Assert.That(assessment.PredictedElapsedS, Is.GreaterThan(0f));
            Assert.That(assessment.OutOfSequenceCount, Is.Zero);
        }

        [Test]
        public void RejectedActionIsCountedButDoesNotCompleteStep()
        {
            submit.Invoke(assessment, new object[]
            {
                "weapon.release",
                "hotas",
                CommandResult.Rejected(999, "Rejected for test.")
            });

            Assert.That(assessment.RejectedCount, Is.EqualTo(1));
            Assert.That(assessment.CompletedRequired, Is.Zero);
            Assert.That(assessment.Timeline.Count, Is.Zero);
        }

        [Test]
        public void ResetSessionFinalizesReportBesideEventLog()
        {
            Accept("target.select");
            string completedReportPath = assessment.ReportPath;
            assessment.ResetSession();

            Assert.That(File.Exists(completedReportPath), Is.True);
            Assert.That(Directory.GetParent(completedReportPath).FullName,
                Is.EqualTo(Path.GetFullPath(Path.Combine(Application.dataPath, "..", "运行记录", "GomsAssessment"))).IgnoreCase);
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(completedReportPath));
            Assert.That(report.status, Is.EqualTo("已结束"));
            Assert.That(report.recordedActionCount, Is.EqualTo(1));
            Assert.That(report.eventLogPath, Does.EndWith("-events.ndjson"));
            Assert.That(File.Exists(report.eventLogPath), Is.True);
            Assert.That(assessment.ReportPath, Is.Not.EqualTo(completedReportPath));
        }

        [Test]
        public void PitchAxisEventsAreTelemetryAndDoNotAccumulateFixedMovementTimes()
        {
            Accept("control.pitch");
            Accept("control.pitch");
            Assert.That(assessment.RecordedActionCount, Is.Zero);
            Assert.That(assessment.PredictedElapsedS, Is.Zero);
            Assert.That(assessment.Timeline, Is.Empty);
            Assert.That(assessment.LastAction.Action, Is.EqualTo("control.pitch"));
        }

        [Test]
        public void StableAcquisitionAddsExactlyOneClosedLoopOperatorAndExportsTrial()
        {
            double start = StartSyntheticPitchTrial();
            for (int i = 1; i <= 10; i++)
                assessment.PitchTrial.Sample(start + i * 0.1, 10f, 0f, 180f, 0f);
            Assert.That(assessment.PitchTrial.Result.status, Is.EqualTo("completed"));
            MethodInfo record = typeof(GomsRealtimeAssessment).GetMethod("RecordPitchOutcome",
                BindingFlags.Instance | BindingFlags.NonPublic);
            record.Invoke(assessment, null);
            record.Invoke(assessment, null);
            Assert.That(assessment.RecordedActionCount, Is.EqualTo(1));
            Assert.That(assessment.Timeline.Count, Is.EqualTo(1));
            Assert.That(assessment.Timeline[0].Segments, Is.Empty,
                "Do not split a measured closed loop into invented perception/hand durations.");
            Assert.That(assessment.PitchActualElapsedS, Is.EqualTo(assessment.PitchTrial.Result.elapsedS));
            Assert.That(assessment.ActualElapsedS,
                Is.EqualTo(assessment.PitchTrial.Result.elapsedS).Within(0.0001),
                "Only the measured trial time, not pre-trial waiting, belongs to the pitch operator.");
            Assert.That(assessment.PredictedElapsedS,
                Is.EqualTo(assessment.PitchTrial.Result.predictedTimeS).Within(0.0001));
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(assessment.ReportPath));
            Assert.That(report.pitchTrials.Length, Is.EqualTo(1));
            Assert.That(report.pitchTrials[0].validForCalibration, Is.True);
            Assert.That(report.pitchSamplesPath, Does.EndWith("-pitch-samples.ndjson"));
        }

        [Test]
        public void ConcurrentContinuousCorrectionsAreNotCountedTwiceDuringPitchTrial()
        {
            StartSyntheticPitchTrial();
            Accept("control.roll");
            Accept("control.throttle");
            Assert.That(assessment.PitchTrial.IsActive, Is.True);
            Assert.That(assessment.PredictedElapsedS, Is.Zero);
            Assert.That(assessment.Timeline, Is.Empty);
        }

        [Test]
        public void OtherCockpitTaskInvalidatesPitchTrialInsteadOfContaminatingCalibration()
        {
            StartSyntheticPitchTrial();
            Accept("weapon.select");
            Assert.That(assessment.PitchTrial.IsActive, Is.False);
            Assert.That(assessment.PitchTrial.Result.status, Is.EqualTo("aborted"));
            Assert.That(assessment.PitchTrial.Result.validForCalibration, Is.False);
            Assert.That(assessment.RecordedActionCount, Is.EqualTo(1));
        }

        [Test]
        public void ResetFinalizesInterruptedTrialWithoutCountingSuccess()
        {
            StartSyntheticPitchTrial();
            string path = assessment.ReportPath;
            assessment.ResetSession();
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(path));
            Assert.That(report.pitchTrials.Length, Is.EqualTo(1));
            Assert.That(report.pitchTrials[0].status, Is.EqualTo("aborted"));
            Assert.That(report.pitchTrials[0].validForCalibration, Is.False);
            Assert.That(report.recordedActionCount, Is.Zero);
            Assert.That(assessment.PitchTrials, Is.Empty);
        }

        [Test]
        public void PitchRateUsesEulerRateWhenAircraftIsRolled()
        {
            var state = new AircraftFastState { RollRad = System.Math.PI / 2,
                BodyAngularVelocityYRadps = 2, BodyAngularVelocityZRadps = 0.5 };
            Assert.That(GomsRealtimeAssessment.PitchRateDegPerS(state),
                Is.EqualTo(-0.5 * 180 / System.Math.PI).Within(0.00001));
        }

        private double StartSyntheticPitchTrial()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            Assert.That(assessment.PitchTrial.Start(new PitchAcquisitionConfig(), 0f, 0f, 180f, now), Is.True);
            var trials = (List<PitchTrialResult>)typeof(GomsRealtimeAssessment)
                .GetField("pitchTrials", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(assessment);
            trials.Add(assessment.PitchTrial.Result);
            return now;
        }

        private void Accept(string action)
        {
            submit.Invoke(assessment, new object[]
            {
                action,
                "keyboard",
                CommandResult.Success("Accepted for test.")
            });
        }
    }
}
