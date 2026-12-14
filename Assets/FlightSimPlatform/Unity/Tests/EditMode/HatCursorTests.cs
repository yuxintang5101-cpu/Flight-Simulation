using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using FlightSim.Platform.Unity.Controls;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace FlightSim.Platform.Unity.Tests.EditMode
{
    public sealed class HatCursorTests
    {
        [Test] public void HatSelectsOneItemImmediatelyThenRepeatsAfterTheHoldDelay()
        {
            var repeat=new HatNavigationRepeat();
            Assert.That(repeat.Tick(Vector2.right,0,out var direction),Is.True);Assert.That(direction,Is.EqualTo(Vector2.right));
            Assert.That(repeat.Tick(Vector2.right,.39,out _),Is.False);
            Assert.That(repeat.Tick(Vector2.right,.4,out _),Is.True);
            Assert.That(repeat.Tick(Vector2.right,.55,out _),Is.False);
            Assert.That(repeat.Tick(Vector2.right,.56,out _),Is.True);
            Assert.That(repeat.Tick(Vector2.zero,.6,out _),Is.False);
            Assert.That(repeat.Tick(Vector2.right,.61,out _),Is.True);
        }
        [Test] public void DirectionChangesAndDiagonalsCauseExactlyOneSelectionStep()
        {
            var repeat=new HatNavigationRepeat();
            Assert.That(repeat.Tick(Vector2.one,0,out var direction),Is.True);Assert.That(direction,Is.EqualTo(Vector2.right));
            Assert.That(repeat.Tick(Vector2.up,.01,out direction),Is.True);Assert.That(direction,Is.EqualTo(Vector2.up));
            Assert.That(repeat.Corrections,Is.EqualTo(1));
            Assert.That(repeat.Tick(Vector2.up,100,out _),Is.True);
            Assert.That(repeat.Tick(Vector2.up,100,out _),Is.False,"A stalled frame must not skip through many controls.");
        }
        [Test] public void HatMigrationOnlyRemovesLegacyWarthogYawAndRunsOnce()
        {
            var profile = new PilotControlProfile();
            profile.Buttons[(int)PilotAction.YawLeft] = new HardwareBinding { VendorId=0x044f, ProductId=0x0402, ControlPath="hat/left" };
            var custom = new HardwareBinding { VendorId=0x044f, ProductId=0x0402, ControlPath="button6" };
            profile.Buttons[(int)PilotAction.YawRight] = custom; profile.Axes[0].Center=.23f;
            Assert.That(PilotInputRouter.MigrateLegacyHatYawBindings(profile), Is.True);
            Assert.That(profile.Buttons[(int)PilotAction.YawLeft].ExplicitlyUnbound, Is.True);
            Assert.That(profile.Buttons[(int)PilotAction.YawRight], Is.SameAs(custom));
            Assert.That(profile.Axes[0].Center, Is.EqualTo(.23f));
            Assert.That(PilotInputRouter.MigrateLegacyHatYawBindings(profile), Is.False);
        }
        [Test] public void DigitalDiagonalIsReadAndCursorConsumesSharedFlightButtons()
        {
            InputSystem.RegisterLayout<Gamepad>("HatValidationPad");
            var device = (Gamepad)InputSystem.AddDevice("HatValidationPad"); var go = new GameObject("HAT test");
            try
            {
                var router=go.AddComponent<PilotInputRouter>(); var profile=new PilotControlProfile { Mode=PilotInputMode.Hotas };
                typeof(PilotInputRouter).GetField("<Profile>k__BackingField", BindingFlags.NonPublic|BindingFlags.Instance).SetValue(router, profile);
                profile.DisplayButtons[(int)DisplayAction.Up]=new HardwareBinding { Layout=device.layout, ControlPath="dpad/up" };
                profile.DisplayButtons[(int)DisplayAction.Right]=new HardwareBinding { Layout=device.layout, ControlPath="dpad/right" };
                profile.DisplayButtons[(int)DisplayAction.Confirm]=new HardwareBinding { Layout=device.layout, ControlPath="buttonSouth" };
                profile.Buttons[(int)PilotAction.WeaponRelease]=new HardwareBinding { Layout=device.layout, ControlPath="buttonSouth" };
                router.InterfaceCursorActive=true;
                InputSystem.QueueStateEvent(device, new GamepadState().WithButton(GamepadButton.DpadUp).WithButton(GamepadButton.DpadRight).WithButton(GamepadButton.South)); InputSystem.Update();
                Assert.That(router.DisplayDirection, Is.EqualTo(Vector2.one));
                Assert.That(router.DisplayHeld(DisplayAction.Confirm), Is.True);
                Assert.That(router.Held(PilotAction.WeaponRelease), Is.False);
                router.Profile.Mode=PilotInputMode.KeyboardMouse; Assert.That(router.DisplayDirection, Is.EqualTo(Vector2.zero));
            }
            finally { InputSystem.RemoveDevice(device); InputSystem.RemoveLayout("HatValidationPad"); UnityEngine.Object.DestroyImmediate(go); }
        }
        [Test] public void LogUsesInvariantNumbersEscapesTargetsAndDistinguishesMisses()
        {
            string directory=Path.Combine(Path.GetTempPath(), "HatLog-"+Guid.NewGuid().ToString("N"));
            var culture=CultureInfo.CurrentCulture; double time=10;
            try
            {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
                using(var log=new HatInteractionLog(directory,"{}",()=>time))
                {
                    time=10.125;
                    log.Record("confirm","hat","Home",0,"screen_bottom_left",Vector2.one,true,false,new Vector2(1.5f,2),0,5,1,"target,\"quoted\"",default,true);
                    log.Record("confirm","touch","Home",0,"screen_bottom_left",Vector2.zero,false,false,Vector2.zero,0,0,0);
                    Assert.That(log.Confirmations,Is.EqualTo(2)); Assert.That(log.Misses,Is.EqualTo(1));
                }
                string csv=File.ReadAllText(Path.Combine(directory,"interactions.csv"));
                Assert.That(csv,Does.Contain(",0.125,")); Assert.That(csv,Does.Contain(",1.5,"));
                Assert.That(csv,Does.Contain("\"target,\"\"quoted\"\"\""));
                Assert.That(File.ReadAllText(Path.Combine(directory,"summary.json")),Does.Contain("\"unhandled_confirmations\":1"));
            }
            finally { CultureInfo.CurrentCulture=culture; Directory.Delete(directory,true); }
        }
        [Test] public void LearningIgnoresTheFrameThatOpenedTheBindingDialog()
        {
            var device=InputSystem.AddDevice<Gamepad>();
            InputSystem.QueueStateEvent(device,new GamepadState().WithButton(GamepadButton.South)); InputSystem.Update();
            var go=new GameObject("HAT learn guard");
            try
            {
                var router=go.AddComponent<PilotInputRouter>();
                typeof(PilotInputRouter).GetField("<Profile>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(router,new PilotControlProfile());
                router.BeginDisplayLearning((int)DisplayAction.Up);
                typeof(PilotInputRouter).GetMethod("PollLearning",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(router,null);
                Assert.That(router.IsListening,Is.True);
                Assert.That(router.Profile.DisplayButtons[(int)DisplayAction.Up].IsBound,Is.False);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); InputSystem.RemoveDevice(device); }
        }
    }
}
