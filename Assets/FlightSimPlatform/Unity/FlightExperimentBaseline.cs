using System;
using FlightSim.Platform.Contracts;

namespace FlightSim.Platform.Unity
{
    /// <summary>A complete, repeatable airborne starting condition for a pitch trial.</summary>
    [Serializable]
    public sealed class FlightExperimentBaseline
    {
        public double initialPitchDeg;
        public double trueAirspeedMps = 180.0;
        public double ellipsoidHeightM = 4265.0;
        public double headingDeg = 285.0;
        public double throttleNormalized = 0.68;
        public double internalFuelFraction = 0.70;

        public FlightExperimentBaseline Clone()
        {
            return (FlightExperimentBaseline)MemberwiseClone();
        }

        public bool TryValidate(out string reason)
        {
            if (!InRange(initialPitchDeg, -45.0, 45.0)) reason = "实验初始俯仰角须为 -45～45° 的有限数值。";
            else if (!InRange(trueAirspeedMps, 60.0, 400.0)) reason = "实验初始真空速须为 60～400 m/s 的有限数值。";
            else if (!InRange(ellipsoidHeightM, 3500.0, 20000.0)) reason = "实验初始椭球高度须为 3500～20000 m 的有限数值。";
            else if (!InRange(headingDeg, 0.0, 360.0)) reason = "实验初始航向须为 0～360° 的有限数值。";
            else if (!InRange(throttleNormalized, 0.0, 1.0)) reason = "实验固定油门须为 0～1 的有限数值。";
            else if (!InRange(internalFuelFraction, 0.05, 1.0)) reason = "实验初始内油比例须为 0.05～1 的有限数值。";
            else { reason = ""; return true; }
            return false;
        }

        public AircraftInitialCondition ToInitialCondition()
        {
            if (!TryValidate(out string reason)) throw new ArgumentException(reason);
            AircraftInitialCondition initial = AircraftInitialCondition.CreateAirborneDefault();
            initial.PitchRad = initialPitchDeg * Math.PI / 180.0;
            initial.RollRad = 0.0;
            initial.HeadingRad = headingDeg * Math.PI / 180.0;
            initial.TrueAirspeedMps = trueAirspeedMps;
            initial.EllipsoidHeightM = ellipsoidHeightM;
            initial.BodyAngularVelocityXRadps = 0.0;
            initial.BodyAngularVelocityYRadps = 0.0;
            initial.BodyAngularVelocityZRadps = 0.0;
            initial.InternalFuelFraction = internalFuelFraction;
            initial.ExternalFuelKg = 0.0;
            initial.LandingGearDown = false;
            initial.Loadout = default;
            return initial;
        }

        private static bool InRange(double value, double minimum, double maximum)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= minimum && value <= maximum;
        }
    }
}
