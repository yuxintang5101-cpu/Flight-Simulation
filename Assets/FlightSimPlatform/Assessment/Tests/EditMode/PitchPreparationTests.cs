using System;
using System.IO;
using System.Reflection;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Core;
using FlightSim.Platform.Unity;
using FlightSim.Platform.Unity.Controls;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FlightSim.Platform.Assessment.Tests
{
    public sealed class PitchPreparationTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private GameObject root;
        private FlightSimulationHost host;
        private GomsRealtimeAssessment assessment;
        private FlightSessionController flightSession;
        private float previousTimeScale;

        [SetUp]
        public void SetUp()
        {
            previousTimeScale = Time.timeScale;
            Time.timeScale = 1f;
            // Keep Awake from opening mission sockets or loading the user's input profile.
            // The real host prepares its own fresh simulation; scripted input is marked
            // non-human and must never become a calibration observation.
            root = new GameObject("Pitch Preparation Test");
            root.SetActive(false);
            host = root.AddComponent<FlightSimulationHost>();
            SetField(host, "enableMissionRuntime", false);
            SetField(host, "enableUdpIntegration", false);
            SetField(host, "enableTcpNdjson", false);
            SetField(host, "readLocalPilotInput", false);
            assessment = root.AddComponent<GomsRealtimeAssessment>();
            SetField(assessment, "host", host);
            assessment.ResetSession();
            BindHostEvent("PilotActionSubmitted", "OnPilotActionSubmitted");
            BindHostEvent("SnapshotUpdated", "OnSnapshotUpdated");
            BindHostEvent("SimulationServiceChanged", "OnPitchSimulationChanged");
        }

        [TearDown]
        public void TearDown()
        {
            // An inactive GameObject does not reliably receive OnDestroy in EditMode.
            if (assessment != null) Invoke(assessment, "OnDestroy");
            if (flightSession != null) Invoke(flightSession, "OnDestroy");
            if (host != null) Invoke(host, "OnDestroy");
            if (root != null) Object.DestroyImmediate(root);
            Time.timeScale = previousTimeScale;
        }

        [Test]
        public void PreparationRestoresCompleteSnapshotAndWaitsWithoutAdvancingOrAcceptingInput()
        {
            Assert.That(assessment.CanStartPitchTrial, Is.False);
            Assert.That(assessment.PreparePitchTrial(), Is.True, assessment.PitchStatusMessage);
            Assert.That(assessment.IsPitchPrepared, Is.True);
            Assert.That(assessment.CanStartPitchTrial, Is.True, assessment.PitchPreparationMessage);
            AircraftSnapshot baseline = host.LatestSnapshot;
            string completeBaseline = JsonUtility.ToJson(baseline);
            Assert.That(baseline.Fast.PitchRad, Is.Zero.Within(1e-10));
            Assert.That(baseline.Fast.TrueAirspeedMps, Is.EqualTo(180d).Within(1e-8));
            Assert.That(baseline.Fast.SimulationTimeS, Is.Zero);
            Assert.That(baseline.Fast.BodyAngularVelocityYRadps, Is.Zero);
            Assert.That(baseline.Systems.Propulsion.EngineRunning, Is.True);
            Assert.That(baseline.Systems.LandingGear.WeightOnWheels, Is.False);
            Assert.That(host.SubmitPilotInput(new PilotControlInput
                { PitchNormalized = 1, RollNormalized = 1, ThrottleNormalized = 1 }), Is.False);
            for (int i = 0; i < 5; i++) Invoke(host, "Update");
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(completeBaseline));
            Assert.That(assessment.PitchTrials, Is.Empty, "Waiting is not an experimental trial.");
            Assert.That(assessment.PreparePitchTrial(), Is.True, assessment.PitchStatusMessage);
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(completeBaseline),
                "Position, velocity, angular rates, fuel, engine and control state must all repeat.");
        }

        [Test]
        public void StartUsesPreparedTimeZeroAndWritesBaselineProvenance()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True, assessment.PitchStatusMessage);
            PitchTrialResult result = assessment.PitchTrial.Result;
            Assert.That(result.preparedStart, Is.True);
            Assert.That(result.preparationId, Is.Not.Empty);
            Assert.That(result.baselineJson, Is.Not.Empty);
            Assert.That(result.initialPitchDeg, Is.Zero.Within(0.00001));
            Assert.That(result.initialPitchRateDegPerS, Is.Zero.Within(0.00001));
            Assert.That(result.initialAirspeedMps, Is.EqualTo(180f).Within(0.00001));
            Assert.That(result.initialThrottle, Is.EqualTo(0.68f).Within(0.00001));
            Assert.That(result.simulationStartTimeS, Is.Zero);
            Assert.That(host.ExperimentPhase, Is.EqualTo(FlightExperimentPhase.Running));
            // A same-frame Update must not consume time that preceded the cue.
            Invoke(host, "Update");
            Assert.That(host.LatestSnapshot.Fast.SimulationTimeS, Is.Zero);
            Assert.That(result.inputSource, Is.EqualTo("programmatic"));
            Assert.That(result.manualControl, Is.False);
            Invoke(assessment, "FlushPitchCue");
            Assert.That(ReadLiveSamples(assessment.PitchSamplesPath), Does.Contain(result.trialId));
        }

        [Test]
        public void InvalidTargetAndChangedBaselineRequireCorrectionWithoutReleasingAircraft()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.StartPitchTrial(0f, 1f), Is.False,
                "The initial attitude is already in this target band.");
            Assert.That(assessment.IsPitchPrepared, Is.True);
            Assert.That(assessment.PitchTrials, Is.Empty);
            assessment.Config.pitchAcquisition.baseline.trueAirspeedMps = 190d;
            Assert.That(assessment.CanStartPitchTrial, Is.False);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.False);
            Assert.That(assessment.IsPitchPrepared, Is.True);
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(host.LatestSnapshot.Fast.TrueAirspeedMps, Is.EqualTo(190d).Within(0.00001));
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True, assessment.PitchStatusMessage);
        }

        [Test]
        public void AbortingThenPreparingKeepsAllTrialsInSameReportAndRestoresInitialState()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            string reportPath = assessment.ReportPath;
            string samplesPath = assessment.PitchSamplesPath;
            string baseline = JsonUtility.ToJson(host.LatestSnapshot);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True);
            string firstId = assessment.PitchTrial.Result.trialId;
            string firstPreparation = assessment.PitchTrial.Result.preparationId;
            assessment.AbortPitchTrial("test abort");
            Assert.That(host.ExperimentPhase, Is.EqualTo(FlightExperimentPhase.Finished));
            Assert.That(assessment.IsPitchExperimentFrozen, Is.True);
            Assert.That(assessment.CanStartPitchTrial, Is.False);
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(baseline));
            Assert.That(assessment.ReportPath, Is.EqualTo(reportPath));
            Assert.That(assessment.PitchSamplesPath, Is.EqualTo(samplesPath));
            Assert.That(assessment.PitchTrials.Count, Is.EqualTo(1));
            Assert.That(assessment.StartPitchTrial(10f, 0.5f), Is.True);
            Assert.That(assessment.PitchTrial.Result.preparationId, Is.Not.EqualTo(firstPreparation));
            assessment.AbortPitchTrial("second test abort");
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(reportPath));
            Assert.That(report.pitchTrials.Length, Is.EqualTo(2));
            Assert.That(report.pitchTrials[0].trialId, Is.EqualTo(firstId));
            Assert.That(report.pitchTrials[0].status, Is.EqualTo("aborted"));
            string samples = ReadLiveSamples(samplesPath);
            Assert.That(samples, Does.Contain(firstId));
            Assert.That(samples, Does.Contain(report.pitchTrials[1].trialId));
        }

        [Test]
        public void CompletedScriptedTrialFreezesButCannotEnterHumanCalibrationMetrics()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True);
            double started = assessment.PitchTrial.Result.startedTimeS;
            for (int i = 1; i <= 10; i++)
                assessment.PitchTrial.Sample(started + i * 0.1, 10f, 0f, 180f, 0f);
            Assert.That(assessment.PitchTrial.Result.status, Is.EqualTo("completed"));
            Invoke(assessment, "RecordPitchOutcome");
            Assert.That(assessment.IsPitchExperimentFrozen, Is.True);
            Assert.That(assessment.PitchTrial.Result.validForCalibration, Is.False);
            Assert.That(assessment.RecordedActionCount, Is.Zero);
            Assert.That(assessment.PitchActualElapsedS, Is.Zero);
            Assert.That(assessment.CanStartPitchTrial, Is.False);
            string reportPath = assessment.ReportPath;
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.ReportPath, Is.EqualTo(reportPath));
            Assert.That(assessment.PitchTrials.Count, Is.EqualTo(1));
        }

        [Test]
        public void PreparationSurvivesFocusLossButActiveTrialIsAbortedAndFrozen()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Invoke(assessment, "OnApplicationFocus", false);
            Assert.That(assessment.IsPitchPrepared, Is.True);
            Assert.That(assessment.PitchTrials, Is.Empty);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True);
            Invoke(assessment, "OnApplicationFocus", false);
            Assert.That(assessment.PitchTrial.IsActive, Is.False);
            Assert.That(assessment.PitchTrial.Result.status, Is.EqualTo("aborted"));
            Assert.That(assessment.IsPitchExperimentFrozen, Is.True);
        }

        [Test]
        public void PausedPreparationCannotStartUntilFlightResumes()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            host.SetSessionPaused(true);
            Assert.That(assessment.CanStartPitchTrial, Is.False);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.False);
            Assert.That(assessment.IsPitchPrepared, Is.True);
            host.SetSessionPaused(false);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True, assessment.PitchStatusMessage);
        }

        [Test]
        public void ResetAssessmentClosesBatchAndReleasesFrozenExperiment()
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True);
            string previousReport = assessment.ReportPath;
            assessment.ResetSession();
            Assert.That(host.IsInExperiment, Is.False);
            Assert.That(assessment.IsPitchExperimentFrozen, Is.False);
            Assert.That(assessment.PitchTrials, Is.Empty);
            Assert.That(assessment.ReportPath, Is.Not.EqualTo(previousReport));
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(previousReport));
            Assert.That(report.status, Is.EqualTo("已结束"));
            Assert.That(report.pitchTrials.Length, Is.EqualTo(1));
            Assert.That(report.pitchTrials[0].status, Is.EqualTo("aborted"));
        }

        [Test]
        public void FirstPreparationArchivesPreviousFlightOnceAndRepeatsRemainInSingleExperimentBatch()
        {
            // Exercise the real session callbacks without loading or saving the personal input profile.
            var router = root.AddComponent<PilotInputRouter>();
            SetField(router, "<Profile>k__BackingField", new PilotControlProfile
                { Mode = PilotInputMode.KeyboardMouse, MouseFlightControl = false });
            host.SetInputRouter(router);
            flightSession = root.AddComponent<FlightSessionController>();
            SetField(flightSession, "<Host>k__BackingField", host);
            SetField(flightSession, "<Input>k__BackingField", router);
            SetField(assessment, "flightSession", flightSession);
            var changed = (Action)Delegate.CreateDelegate(typeof(Action), assessment,
                typeof(GomsRealtimeAssessment).GetMethod("OnFlightScreenChanged", PrivateInstance));
            flightSession.ScreenChanged += changed;
            flightSession.FreePreset = StartupPreset.Airborne;
            Assert.That(flightSession.BeginFreeFlight(), Is.True);
            string oldReport = assessment.ReportPath;
            int previousGeneration = flightSession.SessionGeneration;

            Assert.That(assessment.PreparePitchTrial(), Is.True, assessment.PitchStatusMessage);
            string experimentReport = assessment.ReportPath;
            Assert.That(experimentReport, Is.Not.EqualTo(oldReport));
            Assert.That(flightSession.SessionGeneration, Is.EqualTo(previousGeneration + 1));
            Assert.That(JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(oldReport)).status,
                Is.EqualTo("已结束"));
            Assert.That(assessment.IsPitchPrepared, Is.True,
                "Rotating the old GOMS report must not release the newly prepared aircraft.");
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True, assessment.PitchStatusMessage);
            string firstTrialId = assessment.PitchTrial.Result.trialId;
            assessment.AbortPitchTrial("session test abort");
            Assert.That(assessment.PreparePitchTrial(), Is.True, assessment.PitchStatusMessage);
            Assert.That(flightSession.SessionGeneration, Is.EqualTo(previousGeneration + 1));
            Assert.That(assessment.ReportPath, Is.EqualTo(experimentReport));
            Assert.That(assessment.PitchTrials.Count, Is.EqualTo(1));
            Assert.That(assessment.PitchTrials[0].trialId, Is.EqualTo(firstTrialId));
            GomsAssessmentReport report = JsonUtility.FromJson<GomsAssessmentReport>(File.ReadAllText(experimentReport));
            Assert.That(report.pitchTrials.Length, Is.EqualTo(1));
            Assert.That(report.pitchTrials[0].trialId, Is.EqualTo(firstTrialId));
            Assert.That(report.status, Is.EqualTo("运行中"));
        }

        [TestCase(1d, 0.6d)]
        [TestCase(0d, -0.4d)]
        public void RunningAcceptsPitchWithFixedBaselineThrottleAndFinishedRejectsFurtherInput(
            double requestedThrottle, double pitch)
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            Assert.That(assessment.StartPitchTrial(10f, 1f), Is.True);
            Assert.That(host.SubmitPilotInput(new PilotControlInput
                { PitchNormalized = pitch, ThrottleNormalized = requestedThrottle }), Is.True);
            Assert.That(host.LatestPilotControlInput.PitchNormalized, Is.EqualTo(pitch));
            Assert.That(host.LatestPilotControlInput.ThrottleNormalized, Is.EqualTo(0.68d).Within(1e-10));

            assessment.AbortPitchTrial("input acceptance test");
            Assert.That(host.ExperimentPhase, Is.EqualTo(FlightExperimentPhase.Finished));
            string frozenSnapshot = JsonUtility.ToJson(host.LatestSnapshot);
            Assert.That(host.SubmitPilotInput(new PilotControlInput
                { PitchNormalized = -pitch, ThrottleNormalized = requestedThrottle }), Is.False);
            Assert.That(host.LatestPilotControlInput.PitchNormalized, Is.Zero);
            Assert.That(host.LatestPilotControlInput.ThrottleNormalized, Is.EqualTo(0.68d).Within(1e-10));
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(frozenSnapshot));
        }

        [Test]
        public void PreparedBaselineIsIsolatedFromRequestCloneAndReturnedViewMutations()
        {
            var requested = new FlightExperimentBaseline();
            FlightExperimentBaseline cloned = requested.Clone();
            Assert.That(cloned, Is.Not.SameAs(requested));
            Assert.That(JsonUtility.ToJson(cloned), Is.EqualTo(JsonUtility.ToJson(requested)));
            Assert.That(host.PrepareExperiment(requested).Accepted, Is.True);
            string originalBaseline = JsonUtility.ToJson(host.PreparedExperimentBaseline);
            string originalSnapshot = JsonUtility.ToJson(host.LatestSnapshot);

            requested.initialPitchDeg = 20d;
            requested.trueAirspeedMps = 250d;
            requested.internalFuelFraction = 0.1d;
            cloned.throttleNormalized = 1d;
            FlightExperimentBaseline returnedView = host.PreparedExperimentBaseline;
            returnedView.headingDeg = 15d;
            returnedView.ellipsoidHeightM = 6000d;
            returnedView.throttleNormalized = 0d;

            Assert.That(cloned.initialPitchDeg, Is.Zero, "The explicit clone must not share the request state.");
            Assert.That(JsonUtility.ToJson(host.PreparedExperimentBaseline), Is.EqualTo(originalBaseline));
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(originalSnapshot));
            Assert.That(host.ReleasePreparedExperiment().Accepted, Is.True);
            Assert.That(host.LatestPilotControlInput.ThrottleNormalized, Is.EqualTo(0.68d).Within(1e-10),
                "Changing caller-owned baseline objects must not alter the released experiment.");
        }

        [TestCase(nameof(FlightExperimentBaseline.initialPitchDeg), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.initialPitchDeg), double.PositiveInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.initialPitchDeg), -45.01d)]
        [TestCase(nameof(FlightExperimentBaseline.initialPitchDeg), 45.01d)]
        [TestCase(nameof(FlightExperimentBaseline.trueAirspeedMps), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.trueAirspeedMps), double.PositiveInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.trueAirspeedMps), 59.99d)]
        [TestCase(nameof(FlightExperimentBaseline.trueAirspeedMps), 400.01d)]
        [TestCase(nameof(FlightExperimentBaseline.ellipsoidHeightM), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.ellipsoidHeightM), double.NegativeInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.ellipsoidHeightM), 3499.99d)]
        [TestCase(nameof(FlightExperimentBaseline.ellipsoidHeightM), 20000.01d)]
        [TestCase(nameof(FlightExperimentBaseline.headingDeg), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.headingDeg), double.PositiveInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.headingDeg), -0.01d)]
        [TestCase(nameof(FlightExperimentBaseline.headingDeg), 360.01d)]
        [TestCase(nameof(FlightExperimentBaseline.throttleNormalized), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.throttleNormalized), double.PositiveInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.throttleNormalized), -0.01d)]
        [TestCase(nameof(FlightExperimentBaseline.throttleNormalized), 1.01d)]
        [TestCase(nameof(FlightExperimentBaseline.internalFuelFraction), double.NaN)]
        [TestCase(nameof(FlightExperimentBaseline.internalFuelFraction), double.NegativeInfinity)]
        [TestCase(nameof(FlightExperimentBaseline.internalFuelFraction), 0.049d)]
        [TestCase(nameof(FlightExperimentBaseline.internalFuelFraction), 1.01d)]
        public void InvalidBaselineIsRejectedWithoutReplacingUsablePreparation(string field, double invalidValue)
        {
            Assert.That(assessment.PreparePitchTrial(), Is.True);
            string preparedSnapshot = JsonUtility.ToJson(host.LatestSnapshot);
            string preparedBaseline = JsonUtility.ToJson(host.PreparedExperimentBaseline);
            FlightExperimentBaseline invalid = host.PreparedExperimentBaseline;
            typeof(FlightExperimentBaseline).GetField(field).SetValue(invalid, invalidValue);

            Assert.That(invalid.TryValidate(out string reason), Is.False);
            Assert.That(reason, Is.Not.Empty);
            Assert.That(host.PrepareExperiment(invalid).Accepted, Is.False);
            Assert.That(host.ExperimentPhase, Is.EqualTo(FlightExperimentPhase.Prepared));
            Assert.That(JsonUtility.ToJson(host.LatestSnapshot), Is.EqualTo(preparedSnapshot));
            Assert.That(JsonUtility.ToJson(host.PreparedExperimentBaseline), Is.EqualTo(preparedBaseline));
            Assert.That(assessment.CanStartPitchTrial, Is.True, assessment.PitchPreparationMessage);
        }

        private static string ReadLiveSamples(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }

        private void BindHostEvent(string eventName, string handlerName)
        {
            EventInfo hostEvent = typeof(FlightSimulationHost).GetEvent(eventName);
            MethodInfo handler = typeof(GomsRealtimeAssessment).GetMethod(handlerName, PrivateInstance);
            hostEvent.AddEventHandler(host, Delegate.CreateDelegate(hostEvent.EventHandlerType, assessment, handler));
        }

        private static void SetField(object target, string name, object value)
        {
            target.GetType().GetField(name, PrivateInstance).SetValue(target, value);
        }

        private static void Invoke(object target, string name, params object[] arguments)
        {
            target.GetType().GetMethod(name, PrivateInstance).Invoke(target, arguments);
        }
    }
}
