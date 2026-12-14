using System;
using System.IO;
using FlightSim.Platform.Unity;
using FlightSim.Platform.Unity.Controls;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace FlightSim.Platform.Editor
{
    public sealed class HatHardwareDiagnostics : EditorWindow
    {
        private string exported = "";
        [MenuItem("FlightSim/Controls/HAT Diagnostics")]
        public static void Open() => GetWindow<HatHardwareDiagnostics>("HAT 设备核查");
        private void OnInspectorUpdate() => Repaint();
        private void OnGUI()
        {
            var router = FindObjectOfType<PilotInputRouter>();
            EditorGUILayout.LabelField("拨动灰色 HAT 后检查实际变化的路径", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("8 向 HAT 与二维连续摇杆不同。按压确认需实测；当前确认沿用 button2，返回沿用 button3。", MessageType.Info);
            foreach (var device in InputSystem.devices)
            {
                if (!(device is Joystick) && !(device is Gamepad) && device.description.interfaceName != "HID") continue;
                EditorGUILayout.LabelField(device.description.product, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(device.description.interfaceName + " / " + device.layout);
                foreach (var control in device.allControls)
                    if (control is DpadControl pad) EditorGUILayout.LabelField(control.name, pad.ReadValue().ToString("F2"));
                    else if (control is ButtonControl button && button.isPressed) EditorGUILayout.LabelField("按下", control.path);
            }
            if (router != null)
            {
                EditorGUILayout.LabelField("映射方向 X Y", router.DisplayDirection.ToString());
                foreach (var action in new[] { DisplayAction.Up, DisplayAction.Down, DisplayAction.Left, DisplayAction.Right, DisplayAction.Confirm, DisplayAction.Back })
                    EditorGUILayout.LabelField(action.ToString(), router.BindingLabel(router.Profile.DisplayButtons[(int)action]));
            }
            if (GUILayout.Button("导出设备与映射核查 JSON"))
            {
                string directory = Path.Combine(FlightSimOutputPaths.RootDirectory, "HatInteraction");
                Directory.CreateDirectory(directory);
                exported = Path.Combine(directory, "hardware-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                File.WriteAllText(exported, HatHardwareReport.Capture(router));
            }
            EditorGUILayout.SelectableLabel(exported, GUILayout.Height(40));
        }
    }
}
