using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using FlightSim.Platform.Unity.Controls;
using FlightSim.Platform.Presentation.LowerDisplay;
using FlightSim.Platform.Contracts;
using FlightSim.Platform.Data;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.TestTools;

namespace FlightSim.Platform.Presentation.Tests
{
    public sealed class HatInterfaceCursorTests
    {
        [UnityTest] public IEnumerator WhiteFrameTraversesEveryUsableButtonAndConfirmsTheSelection()
        {
            yield return new EnterPlayMode();
            var events=new GameObject("HAT events",typeof(EventSystem));
            var canvas=new GameObject("HAT test UI",typeof(RectTransform),typeof(Canvas),typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode=RenderMode.ScreenSpaceOverlay;
            var owner=new GameObject("HAT owner");var cursor=owner.AddComponent<HatInterfaceCursor>();
            var buttons=new List<Button>();
            for(int i=0;i<6;i++)
            {
                var go=new GameObject("Target "+i,typeof(RectTransform),typeof(Image),typeof(Button));go.transform.SetParent(canvas.transform,false);
                var rect=go.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=Vector2.one*.5f;
                rect.anchoredPosition=new Vector2((i%3-1)*160,(i<3?1:-1)*65);rect.sizeDelta=new Vector2(130,70);
                buttons.Add(go.GetComponent<Button>());
            }
            buttons[1].interactable=false;buttons[4].gameObject.SetActive(false);
            cursor.Initialize(null);
            typeof(HatInterfaceCursor).GetProperty("Active").GetSetMethod(true).Invoke(cursor,new object[]{true});
            try
            {
                int count=0;foreach(var button in buttons)button.onClick.AddListener(()=>count++);
                yield return null;cursor.RefreshFocus();
                Assert.That(cursor.SelectedControl,Is.SameAs(buttons[0]));
                Assert.That(owner.transform.Find("HAT Selection/White Focus Frame").gameObject.activeInHierarchy,Is.True);
                var visited=new HashSet<Selectable>();
                for(int i=0;i<4;i++)
                {
                    visited.Add(cursor.SelectedControl);
                    Assert.That(cursor.FocusBounds.center,Is.EqualTo(cursor.Position));
                    Assert.That(cursor.Confirm(Vector2.zero),Is.True);
                    cursor.Navigate(Vector2.right);
                }
                Assert.That(visited.SetEquals(new Selectable[]{buttons[0],buttons[2],buttons[3],buttons[5]}),Is.True);
                Assert.That(count,Is.EqualTo(4));Assert.That(cursor.SelectedControl,Is.SameAs(buttons[0]));
                Assert.That(cursor.Navigate(Vector2.down),Is.True);Assert.That(cursor.SelectedControl,Is.SameAs(buttons[3]));
                buttons[3].interactable=false;cursor.RefreshFocus();Assert.That(cursor.SelectedControl,Is.Not.SameAs(buttons[3]));
                var modal=new GameObject("Modal blocker",typeof(RectTransform),typeof(Image));modal.transform.SetParent(canvas.transform,false);
                var modalRect=modal.GetComponent<RectTransform>();modalRect.anchorMin=Vector2.zero;modalRect.anchorMax=Vector2.one;modalRect.offsetMin=modalRect.offsetMax=Vector2.zero;
                yield return null;cursor.RefreshFocus();
                Assert.That(cursor.SelectedControl,Is.Null);Assert.That(cursor.Confirm(Vector2.zero),Is.False);
                Assert.That(owner.transform.Find("HAT Selection/White Focus Frame").gameObject.activeInHierarchy,Is.False);
                Object.Destroy(modal);yield return null;cursor.RefreshFocus();Assert.That(cursor.SelectedControl,Is.Not.Null);
                Assert.That(owner.GetComponentInChildren<Image>(true).color,Is.EqualTo(Color.white));
            }
            finally{Object.DestroyImmediate(owner);Object.DestroyImmediate(canvas);Object.DestroyImmediate(events);}
            yield return new ExitPlayMode();
        }

        [Test] public void IrregularLayoutsAreCompletelyReachableAndWrapInBothDirections()
        {
            var bounds=new List<Rect>{new Rect(0,500,500,30),new Rect(550,500,50,30),new Rect(30,300,100,50),
                new Rect(800,150,90,30),new Rect(0,0,40,40),new Rect(60,0,40,40)};
            for(int start=0;start<bounds.Count;start++)
            {
                int current=start;var visited=new HashSet<int>();
                for(int i=0;i<bounds.Count;i++){visited.Add(current);current=FocusNavigation.Next(bounds,current,Vector2.right);}
                Assert.That(visited.Count,Is.EqualTo(bounds.Count));Assert.That(current,Is.EqualTo(start));
                int right=FocusNavigation.Next(bounds,start,Vector2.right);
                Assert.That(FocusNavigation.Next(bounds,right,Vector2.left),Is.EqualTo(start));
            }
            Assert.That(FocusNavigation.Next(bounds,0,Vector2.down),Is.EqualTo(2));
        }

        [Test] public void AllMfdPagesModulesMenusAndDialogsExposeEveryEnabledSelection()
        {
            var root=new GameObject("Focus composition",typeof(RectTransform));
            var painter=new LowerDisplayPainter(root.GetComponent<RectTransform>(),Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"),0);
            var composer=new LowerDisplayComposer(painter){Focused=true};
            var data=new LowerDisplayData{Aircraft=new AircraftDataSnapshot{IsValid=true,HasFast=true,HasSystems=true,
                Fast=new AircraftFastState{SimulationTimeS=1},Systems=new AircraftSystemsState{SimulationTimeS=1,Electrical=new ElectricalState{AvionicsBusPowered=true}}}};
            var states=new List<LowerDisplayState>();
            for(int p=0;p<3;p++)states.Add(new LowerDisplayState{Page=(MfdPage)p});
            for(int m=0;m<7;m++)states.Add(new LowerDisplayState{Expanded=(MfdModule)m});
            states.Add(new LowerDisplayState{MenuSlot=0});
            foreach(string dialog in new[]{"alerts","mission","help"})states.Add(new LowerDisplayState{Dialog=dialog});
            try
            {
                foreach(var state in states)
                {
                    composer.Draw(data,state);
                    int count=composer.Hits.FindAll(hit=>hit.Enabled).Count;Assert.That(count,Is.GreaterThan(0));
                    int first=LowerDisplayState.Navigate(composer.Hits,"missing",Vector2.zero),current=first;
                    var visited=new HashSet<int>();
                    for(int i=0;i<count;i++)
                    {
                        visited.Add(current);Assert.That(composer.Hits[current].Enabled,Is.True);
                        foreach(var direction in new[]{Vector2.up,Vector2.down,Vector2.left,Vector2.right})
                            Assert.That(LowerDisplayState.Navigate(composer.Hits,composer.Hits[current].Id,direction),Is.GreaterThanOrEqualTo(0));
                        current=LowerDisplayState.Navigate(composer.Hits,composer.Hits[current].Id,Vector2.right);
                    }
                    Assert.That(visited.Count,Is.EqualTo(count));Assert.That(current,Is.EqualTo(first));
                    Assert.That(composer.Hits.Exists(hit=>hit.Id==state.FocusId&&hit.Enabled),Is.True);
                    if(state.MenuSlot>=0)Assert.That(composer.Hits.TrueForAll(hit=>hit.Id.StartsWith("assign-")),Is.True);
                    if(!string.IsNullOrEmpty(state.Dialog))Assert.That(composer.Hits.Exists(hit=>hit.Id=="page-0"),Is.False);
                }
            }
            finally{Object.DestroyImmediate(root);}
        }
    }
}

