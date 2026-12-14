using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace FlightSim.Platform.Unity.Controls
{
    public static class HatHardwareReport
    {
        [Serializable] private sealed class Report
        {
            public int SchemaVersion = 2;
            public string CapturedUtc, UnityVersion;
            public string NavigationMode = "discrete_focus_white_frame";
            public float InitialRepeatDelaySeconds = HatNavigationRepeat.InitialDelaySeconds;
            public float RepeatIntervalSeconds = HatNavigationRepeat.RepeatIntervalSeconds;
            public string HatPressConfirmation = "Unverified: confirmation uses a separate mapped button.";
            public PilotControlProfile Profile;
            public bool ProfileAvailable;
            public List<Device> Devices = new List<Device>();
        }
        [Serializable] private sealed class Device
        {
            public string Product, Manufacturer, Interface, Layout, Capabilities;
            public List<Control> Controls = new List<Control>();
        }
        [Serializable] private sealed class Control
        {
            public string Path, Layout, ValueType, Format;
            public uint OffsetBytes, OffsetBits, SizeBits;
        }
        public static string Capture(PilotInputRouter router)
        {
            var report = new Report { CapturedUtc = DateTime.UtcNow.ToString("O"), UnityVersion = Application.unityVersion, Profile = router?.Profile, ProfileAvailable = router?.Profile != null };
            foreach (var device in InputSystem.devices)
            {
                if (!(device is Joystick) && !(device is Gamepad) && device.description.interfaceName != "HID") continue;
                var item = new Device { Product = device.description.product, Manufacturer = device.description.manufacturer,
                    Interface = device.description.interfaceName, Layout = device.layout, Capabilities = device.description.capabilities };
                foreach (var control in device.allControls)
                {
                    if (!(control is AxisControl) && !(control is DpadControl) && !(control is StickControl)) continue;
                    item.Controls.Add(new Control { Path = control.path, Layout = control.layout, ValueType = control.valueType.Name,
                        Format = control.stateBlock.format.ToString(), OffsetBytes = control.stateBlock.byteOffset,
                        OffsetBits = control.stateBlock.bitOffset, SizeBits = control.stateBlock.sizeInBits });
                }
                report.Devices.Add(item);
            }
            return JsonUtility.ToJson(report, true);
        }
    }
}
