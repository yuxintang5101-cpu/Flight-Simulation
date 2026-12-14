using System.IO;
using UnityEngine;

namespace FlightSim.Platform.Unity
{
    /// <summary>
    /// Keep generated files beside the Unity project (or beside a standalone build),
    /// outside Assets so Unity does not import changing logs as project assets.
    /// </summary>
    public static class FlightSimOutputPaths
    {
        public static string RootDirectory => Path.GetFullPath(
            Path.Combine(Application.dataPath, "..", "运行记录"));

        public static string FlightLogs => Path.Combine(RootDirectory, "FlightLogs");
        public static string FlightReports => Path.Combine(RootDirectory, "FlightReports");
        public static string GomsAssessment => Path.Combine(RootDirectory, "GomsAssessment");
    }
}
