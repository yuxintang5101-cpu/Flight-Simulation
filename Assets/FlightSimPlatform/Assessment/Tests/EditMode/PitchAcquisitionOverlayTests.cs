using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace FlightSim.Platform.Assessment.Tests
{
    public sealed class PitchAcquisitionOverlayTests
    {
        [TestCase(1920, 400, 400f / 504f)]
        [TestCase(1920, 1080, 1f)]
        [TestCase(200, 1080, 0.5f)]
        [TestCase(200, 400, 0.5f)]
        [TestCase(1920, 504, 1f)]
        [TestCase(3840, 2160, 1f)]
        public void DisplayScaleFitsAvailableWindowAndDoesNotChangeWhenSettingsAreCollapsed(
            int width, int height, float expected)
        {
            MethodInfo calculate = typeof(PitchAcquisitionOverlay).GetMethod("CalculateDisplayScale",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(calculate, Is.Not.Null);
            ParameterInfo[] parameters = calculate.GetParameters();
            Assert.That(parameters.Length, Is.EqualTo(2), "The display gain must not depend on settings visibility.");
            Assert.That(parameters[0].ParameterType, Is.EqualTo(typeof(int)));
            Assert.That(parameters[1].ParameterType, Is.EqualTo(typeof(int)));
            var root = new GameObject("Pitch Overlay Scale Test");
            root.SetActive(false);
            try
            {
                var overlay = root.AddComponent<PitchAcquisitionOverlay>();
                FieldInfo visible = typeof(PitchAcquisitionOverlay).GetField("settingsVisible",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                visible.SetValue(overlay, true);
                float expanded = (float)calculate.Invoke(null, new object[] { width, height });
                visible.SetValue(overlay, false);
                float collapsed = (float)calculate.Invoke(null, new object[] { width, height });
                Assert.That(expanded, Is.EqualTo(expected).Within(0.00001f));
                Assert.That(collapsed, Is.EqualTo(expected).Within(0.00001f));
                Assert.That(collapsed, Is.EqualTo(expanded),
                    "Toggling F11 must not alter the physical angle/error display gain.");
                Assert.That(expanded, Is.InRange(0.05f, 1f));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
