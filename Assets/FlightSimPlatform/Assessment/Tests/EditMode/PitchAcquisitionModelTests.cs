using System;
using NUnit.Framework;

namespace FlightSim.Platform.Assessment.Tests
{
    public sealed class PitchAcquisitionModelTests
    {
        [Test]
        public void DifficultyUsesFullAngularWidthAndIsInvariantToLinearPixelScaling()
        {
            float angular = PitchAcquisitionTrial.IndexOfDifficulty(10f, 1f);
            float pixels = PitchAcquisitionTrial.IndexOfDifficulty(92f, 9.2f);
            Assert.That(angular, Is.EqualTo(2.5849625f).Within(0.000001f));
            Assert.That(pixels, Is.EqualTo(angular).Within(0.000001f));
            Assert.That(PitchAcquisitionTrial.Predict(10f, 1f, 0.2f, 0.5f),
                Is.EqualTo(0.2f + 0.5f * angular).Within(0.000001f));
        }

        [Test]
        public void DifficultyAndPredictionRejectNonfiniteOrInvalidInputs()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => PitchAcquisitionTrial.IndexOfDifficulty(float.NaN, 1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => PitchAcquisitionTrial.IndexOfDifficulty(10f, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => PitchAcquisitionTrial.Predict(10f, 1f, 0.2f, float.PositiveInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => PitchAcquisitionTrial.Predict(10f, 1f, -20f, 0.5f));
        }

        [Test]
        public void StartRejectsAlreadyAcquiredTargetIncludingExactToleranceBoundary()
        {
            var trial = new PitchAcquisitionTrial();
            Assert.That(trial.Start(new PitchAcquisitionConfig(), 9f, 0f, 100f, 0d), Is.False);
            Assert.That(trial.IsActive, Is.False);
            Assert.That(trial.Result, Is.Null);
            Assert.That(trial.LastError, Is.Not.Empty);
        }

        [Test]
        public void InvalidConfigOrStateCannotCreateTrial()
        {
            var config = new PitchAcquisitionConfig { targetPitchDeg = float.NaN };
            var trial = new PitchAcquisitionTrial();
            Assert.That(PitchAcquisitionTrial.TryValidate(config, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(trial.Start(config, 0f, 0f, 100f, 0d), Is.False);
            config.targetPitchDeg = 10f;
            Assert.That(trial.Start(config, 0f, float.NaN, 100f, 0d), Is.False);
            Assert.That(trial.Start(config, 0f, 0f, -1f, 0d), Is.False);
            Assert.That(trial.Start(config, 0f, 0f, 100f, double.NaN), Is.False);
            config.timeoutS = config.dwellTimeS;
            Assert.That(trial.Start(config, 0f, 0f, 100f, 0d), Is.False);
            Assert.That(trial.IsActive, Is.False);
        }

        [Test]
        public void FirstInBandSampleStartsDwellAndExactBoundariesComplete()
        {
            var trial = Start();
            Assert.That(trial.Sample(1d, 9f, 1f, 100f, -0.1f), Is.False);
            Assert.That(trial.DwellProgressS, Is.Zero);
            Assert.That(trial.Sample(1.25d, 9f, 1f, 100f, -0.1f), Is.False);
            Assert.That(trial.Sample(1.5d, 11f, -1f, 100f, 0f), Is.False);
            Assert.That(trial.Sample(1.75d, 10f, 0f, 100f, 0f), Is.True);
            Assert.That(trial.IsActive, Is.False);
            Assert.That(trial.Result.status, Is.EqualTo("completed"));
            Assert.That(trial.Result.elapsedS, Is.EqualTo(1.75d));
            Assert.That(trial.Result.firstEntryElapsedS, Is.EqualTo(1d));
            Assert.That(trial.Result.sampleCount, Is.EqualTo(4));
            Assert.That(trial.Result.validForCalibration, Is.True);
            Assert.That(trial.Sample(2d, 10f, 0f, 100f, 0f), Is.False);
        }

        [Test]
        public void FastPassThroughTargetDoesNotAccumulateDwell()
        {
            var trial = Start();
            trial.Sample(0.25d, 10f, 10f, 100f, 0f);
            trial.Sample(0.5d, 11f, 5f, 100f, 0f);
            trial.Sample(0.75d, 12f, 1f, 100f, 0f);
            Assert.That(trial.IsActive, Is.True);
            Assert.That(trial.DwellProgressS, Is.Zero);
            Assert.That(trial.Result.bandExitCount, Is.EqualTo(1));
            Assert.That(trial.Result.firstEntryElapsedS, Is.EqualTo(0.25d));
        }

        [Test]
        public void RateExcursionResetsDwellEvenWhenAngleRemainsInsideBand()
        {
            var trial = Start();
            trial.Sample(0.25d, 10f, 0f, 100f, 0f);
            trial.Sample(0.5d, 10f, 0f, 100f, 0f);
            trial.Sample(0.75d, 10f, 1.01f, 100f, 0f);
            Assert.That(trial.DwellProgressS, Is.Zero);
            Assert.That(trial.Result.bandExitCount, Is.Zero);
            trial.Sample(1d, 10f, 0f, 100f, 0f);
            trial.Sample(1.25d, 10f, 0f, 100f, 0f);
            trial.Sample(1.5d, 10f, 0f, 100f, 0f);
            Assert.That(trial.IsActive, Is.True);
            Assert.That(trial.Sample(1.75d, 10f, 0f, 100f, 0f), Is.True);
        }

        [Test]
        public void UnobservedSamplingGapCannotBeCountedAsStableTime()
        {
            var trial = Start();
            trial.Sample(0.25d, 10f, 0f, 100f, 0f);
            trial.Sample(0.5d, 10f, 0f, 100f, 0f);
            Assert.That(trial.Sample(2d, 10f, 0f, 100f, 0f), Is.False);
            Assert.That(trial.DwellProgressS, Is.Zero);
            trial.Sample(2.25d, 10f, 0f, 100f, 0f);
            trial.Sample(2.5d, 10f, 0f, 100f, 0f);
            Assert.That(trial.Sample(2.75d, 10f, 0f, 100f, 0f), Is.True);
        }

        [Test]
        public void TrialSnapshotsConfigAndCannotBeRestartedWhileActive()
        {
            var config = new PitchAcquisitionConfig();
            var trial = Start(config);
            string id = trial.Result.trialId;
            config.targetPitchDeg = 30f;
            config.toleranceDeg = 0.1f;
            config.participantId = "changed";
            Assert.That(trial.Start(config, 0f, 0f, 100f, 0.1d), Is.False);
            Assert.That(trial.Result.trialId, Is.EqualTo(id));
            trial.Sample(0.25d, 10f, 0f, 100f, 0f);
            trial.Sample(0.5d, 10f, 0f, 100f, 0f);
            trial.Sample(0.75d, 10f, 0f, 100f, 0f);
            Assert.That(trial.Sample(1d, 10f, 0f, 100f, 0f), Is.True);
            Assert.That(trial.Result.targetPitchDeg, Is.EqualTo(10f));
            Assert.That(trial.Result.participantId, Is.EqualTo("pilot-01"));
        }

        [Test]
        public void CompleteAtExactDeadlineSucceedsButCompletionAfterDeadlineTimesOut()
        {
            var config = new PitchAcquisitionConfig { timeoutS = 1f };
            var exact = Start(config);
            exact.Sample(0.25d, 10f, 0f, 100f, 0f);
            exact.Sample(0.5d, 10f, 0f, 100f, 0f);
            exact.Sample(0.75d, 10f, 0f, 100f, 0f);
            Assert.That(exact.Sample(1d, 10f, 0f, 100f, 0f), Is.True);
            var late = Start(config);
            late.Sample(0.3d, 10f, 0f, 100f, 0f);
            late.Sample(0.55d, 10f, 0f, 100f, 0f);
            late.Sample(0.8d, 10f, 0f, 100f, 0f);
            Assert.That(late.Sample(1.05d, 10f, 0f, 100f, 0f), Is.False);
            Assert.That(late.Result.status, Is.EqualTo("timeout"));
            Assert.That(late.Result.validForCalibration, Is.False);
        }

        [Test]
        public void TimeoutWithoutAcquisitionPreservesFailedTrial()
        {
            var trial = Start();
            Assert.That(trial.Sample(45d, 0f, 0f, 100f, 0f), Is.False);
            Assert.That(trial.IsActive, Is.False);
            Assert.That(trial.Result.status, Is.EqualTo("timeout"));
            Assert.That(trial.Result.elapsedS, Is.EqualTo(45d));
            Assert.That(trial.Result.firstEntryTimeS, Is.EqualTo(-1d));
        }

        [TestCase(0d)]
        [TestCase(-1d)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void NonIncreasingOrNonfiniteTimeAbortsWithoutCorruptingElapsed(double invalidTime)
        {
            var trial = Start();
            trial.Sample(invalidTime, 10f, 0f, 100f, 0f);
            Assert.That(trial.IsActive, Is.False);
            Assert.That(trial.Result.status, Is.EqualTo("aborted"));
            Assert.That(trial.Result.reason, Is.EqualTo("invalid_sample_time"));
            Assert.That(trial.Result.elapsedS, Is.Zero);
        }

        [Test]
        public void NonfiniteStateAbortsAndManualAbortCannotReturnSuccess()
        {
            var invalid = Start();
            invalid.Sample(0.1d, float.NaN, 0f, 100f, 0f);
            Assert.That(invalid.Result.status, Is.EqualTo("aborted"));
            Assert.That(invalid.Result.validForCalibration, Is.False);
            var manual = Start();
            manual.Sample(0.25d, 10f, 0f, 100f, 0f);
            manual.Abort(0.5d, "simulation_paused");
            Assert.That(manual.Result.status, Is.EqualTo("aborted"));
            Assert.That(manual.Result.reason, Is.EqualTo("simulation_paused"));
            Assert.That(manual.Result.elapsedS, Is.EqualTo(0.5d));
            Assert.That(manual.DwellProgressS, Is.Zero);
        }

        [Test]
        public void DownwardAcquisitionHasPositiveAmplitudeAndDirectionalOvershoot()
        {
            var trial = Start(new PitchAcquisitionConfig { targetPitchDeg = -10f });
            trial.Sample(0.25d, -13f, -2f, 100f, 0f);
            Assert.That(trial.Result.direction, Is.EqualTo("down"));
            Assert.That(trial.Result.amplitudeDeg, Is.EqualTo(10f));
            Assert.That(trial.Result.overshootDeg, Is.EqualTo(3f));
        }

        [Test]
        public void AutomatedTrialIsExcludedFromHumanCalibrationEvenIfItCompletes()
        {
            var trial = Start();
            trial.Result.manualControl = false;
            trial.Result.inputSource = "automation";
            trial.Sample(0.25d, 10f, 0f, 100f, 0f);
            trial.Sample(0.5d, 10f, 0f, 100f, 0f);
            trial.Sample(0.75d, 10f, 0f, 100f, 0f);
            Assert.That(trial.Sample(1d, 10f, 0f, 100f, 0f), Is.True);
            Assert.That(trial.Result.validForCalibration, Is.False);
        }

        private static PitchAcquisitionTrial Start(PitchAcquisitionConfig config = null)
        {
            var trial = new PitchAcquisitionTrial();
            Assert.That(trial.Start(config ?? new PitchAcquisitionConfig(), 0f, 0f, 100f, 0d), Is.True,
                trial.LastError);
            return trial;
        }
    }
}
