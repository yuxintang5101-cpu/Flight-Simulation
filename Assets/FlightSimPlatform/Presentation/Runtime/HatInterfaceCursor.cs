using System;
using System.Collections.Generic;
using System.IO;
using FlightSim.Platform.Unity;
using FlightSim.Platform.Unity.Controls;
using FlightSim.Platform.Presentation.LowerDisplay;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace FlightSim.Platform.Presentation
{
    /// <summary>Discrete white-frame selection across shell controls and the MFD hit list.</summary>
    [DefaultExecutionOrder(-470), DisallowMultipleComponent]
    public sealed class HatInterfaceCursor : MonoBehaviour
    {
        public Vector2 Position { get; private set; }
        public Rect FocusBounds { get; private set; }
        public Selectable SelectedControl => selected;
        public int FocusSteps { get; private set; }
        public string LogDirectory => log?.DirectoryPath ?? "";
        public bool Active { get; private set; }
        private FlightSessionController session;
        private LowerDisplayController lower;
        private readonly HatNavigationRepeat repeat = new HatNavigationRepeat();
        private HatInteractionLog log;
        private RectTransform frame;
        private bool external, mfd, hasContext, hasFocus, logFailed, primaryFlightFocus;
        private string context, focusId="", selectedPath="";
        private FlightScreen loggedScreen;
        private Vector2 lastRaw, previousHardwareDirection;
        private float pathDistance, nextSample;
        private Selectable selected;
        private readonly List<Selectable> candidates=new List<Selectable>();
        private readonly List<Rect> candidateBounds=new List<Rect>();
        private readonly List<Vector2> candidatePoints=new List<Vector2>();
        private readonly List<RaycastResult> hits=new List<RaycastResult>();
        private readonly Vector3[] corners=new Vector3[4];

        public void Initialize(FlightSessionController controller)
        {
            session=controller;
            var root=new GameObject("HAT Selection",typeof(RectTransform),typeof(Canvas));
            root.transform.SetParent(transform,false);
            var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=1000;
            frame=new GameObject("White Focus Frame",typeof(RectTransform)).GetComponent<RectTransform>();
            frame.SetParent(root.transform,false);
            AddEdge("Top",new Vector2(0,1),Vector2.one,new Vector2(0,-3),Vector2.zero);
            AddEdge("Bottom",Vector2.zero,new Vector2(1,0),Vector2.zero,new Vector2(0,3));
            AddEdge("Left",Vector2.zero,new Vector2(0,1),Vector2.zero,new Vector2(3,0));
            AddEdge("Right",new Vector2(1,0),Vector2.one,new Vector2(-3,0),Vector2.zero);
            frame.gameObject.SetActive(false);
        }
        private void AddEdge(string name,Vector2 min,Vector2 max,Vector2 offsetMin,Vector2 offsetMax)
        {
            var edge=new GameObject(name,typeof(RectTransform),typeof(Image));
            edge.transform.SetParent(frame,false);var rect=edge.GetComponent<RectTransform>();
            rect.anchorMin=min;rect.anchorMax=max;rect.offsetMin=offsetMin;rect.offsetMax=offsetMax;
            var image=edge.GetComponent<Image>();image.color=Color.white;image.raycastTarget=false;
        }
        private void Update()
        {
            if(session?.Input==null)return;
            var router=session.Input;
            if(lower==null)lower=FindObjectOfType<LowerDisplayController>();
            bool connected=router.DisplayBindingConnected(DisplayAction.Up)||router.DisplayBindingConnected(DisplayAction.Down)||
                router.DisplayBindingConnected(DisplayAction.Left)||router.DisplayBindingConnected(DisplayAction.Right);
            bool available=Application.isFocused&&router.HardwareEnabled&&connected&&!router.IsListening&&!router.IsCalibrating;
            Vector2 raw=available?router.DisplayDirection:Vector2.zero;
            bool flying=session.Screen==FlightScreen.Flying;
            if(!flying)primaryFlightFocus=false;
            bool toggle=flying&&lower!=null&&(Input.GetKeyDown(KeyCode.F6)||router.DisplayPressed(DisplayAction.ToggleFocus));
            if(toggle)
            {
                if(router.DisplayFocused){lower.SetFocused(false);primaryFlightFocus=available;}
                else if(primaryFlightFocus)primaryFlightFocus=false;
                else lower.SetFocused(true);
            }
            if(!toggle&&flying&&available&&raw!=Vector2.zero&&previousHardwareDirection==Vector2.zero&&lower!=null&&!router.DisplayFocused&&!primaryFlightFocus)
                lower.SetFocused(true);
            previousHardwareDirection=raw;
            Active=available&&(!flying||router.DisplayFocused||primaryFlightFocus);
            router.InterfaceCursorActive=Active;
            bool nextMfd=flying&&router.DisplayFocused&&lower!=null;
            bool nextExternal=nextMfd&&lower.ExternalCursorRoot!=null;
            string nextContext=session.Screen+(nextMfd?nextExternal?"/external":"/popup":"/primary");
            if(!hasContext||nextContext!=context)
            {
                if(hasContext)Record("context_end",lastRaw);
                context=nextContext;external=nextExternal;mfd=nextMfd;loggedScreen=session.Screen;hasContext=true;
                // Enter on the MFD must not also submit the previously selected shell button.
                if(mfd&&EventSystem.current!=null)EventSystem.current.SetSelectedGameObject(null);
                hasFocus=false;focusId="";selected=null;selectedPath="";pathDistance=0;FocusSteps=0;repeat.Reset();lastRaw=Vector2.zero;
                Record("context",Vector2.zero);
            }
            if(Active)
            {
                RefreshFocus();
                if(raw!=Vector2.zero||router.DisplayPressed(DisplayAction.Confirm))EnsureLog();
                if(repeat.Tick(raw,Time.unscaledTimeAsDouble,out var direction))Navigate(direction);
                if(raw!=lastRaw||Time.unscaledTime>=nextSample)
                {
                    Record(raw!=lastRaw?"input":"sample",raw);
                    lastRaw=raw;nextSample=Time.unscaledTime+1f/30;
                }
                if(router.DisplayPressed(DisplayAction.Confirm))Confirm(raw);
                if(router.DisplayPressed(DisplayAction.Back))
                {
                    Record("back",raw);
                    if(flying&&!primaryFlightFocus&&lower!=null)
                    {lower.BackFromCursor();if(!router.DisplayFocused)primaryFlightFocus=true;}
                    else session.Back();
                }
            }
            UpdateFrame();
            if(Input.GetMouseButtonDown(0)&&Input.touchCount==0&&!ExternalPhysicalPointer())RecordDirect(Input.mousePosition,"mouse");
            else if(Input.GetMouseButton(0)&&Input.touchCount==0&&!ExternalPhysicalPointer())RecordDirect(Input.mousePosition,"mouse","sample");
            foreach(var touch in Input.touches)if(!ExternalPhysicalPointer())
                RecordDirect(touch.position,"touch",touch.phase==TouchPhase.Began?"confirm":
                    touch.phase==TouchPhase.Ended||touch.phase==TouchPhase.Canceled?"release":"sample");
        }
        private void LateUpdate(){if(Active){RefreshFocus();UpdateFrame();}}
        private void UpdateFrame()
        {
            if(frame==null)return;
            frame.gameObject.SetActive(Active&&!mfd&&selected!=null&&hasFocus);
            if(hasFocus&&!mfd){frame.position=FocusBounds.center;frame.sizeDelta=FocusBounds.size+Vector2.one*6;}
        }
        public void RefreshFocus()
        {
            if(mfd)
            {
                if(lower.TryGetFocusedTarget(out var target))
                    SetFocus(target.Id,new Rect(target.Bounds.x,1024-target.Bounds.yMax,target.Bounds.width,target.Bounds.height),false);
                else {hasFocus=false;UpdateFrame();}
                return;
            }
            CollectCandidates();
            int current=selected!=null?candidates.IndexOf(selected):-1;
            if(current<0&&!string.IsNullOrEmpty(selectedPath))
                current=candidates.FindIndex(candidate=>TargetPath(candidate.transform)==selectedPath);
            if(current<0)current=FocusNavigation.Next(candidateBounds,-1,Vector2.zero);
            if(current<0){selected=null;hasFocus=false;UpdateFrame();return;}
            Select(current,false);
        }
        public bool Navigate(Vector2 direction)
        {
            RefreshFocus();Vector2 before=Position;string beforeId=focusId;
            if(mfd)
            {
                lower.MoveFocus(new Vector2(direction.x,-direction.y));
                if(lower.TryGetFocusedTarget(out var target))
                    SetFocus(target.Id,new Rect(target.Bounds.x,1024-target.Bounds.yMax,target.Bounds.width,target.Bounds.height),true);
            }
            else
            {
                int next=FocusNavigation.Next(candidateBounds,candidates.IndexOf(selected),direction);
                if(next>=0)Select(next,true);
            }
            bool changed=hasFocus&&beforeId!=focusId;
            Record("navigate",direction,changed?Vector2.Distance(before,Position):0,changed);
            return changed;
        }
        private void Select(int index,bool countStep)
        {
            selected=candidates[index];selectedPath=TargetPath(selected.transform);
            if(EventSystem.current!=null&&EventSystem.current.currentSelectedGameObject!=selected.gameObject)
                EventSystem.current.SetSelectedGameObject(selected.gameObject);
            SetFocus(selectedPath,candidateBounds[index],countStep);
        }
        private void SetFocus(string id,Rect bounds,bool countStep)
        {
            if(countStep&&hasFocus&&id!=focusId){pathDistance+=Vector2.Distance(Position,bounds.center);FocusSteps++;}
            focusId=id;FocusBounds=bounds;Position=bounds.center;hasFocus=true;UpdateFrame();
        }
        private void CollectCandidates()
        {
            candidates.Clear();candidateBounds.Clear();candidatePoints.Clear();Canvas.ForceUpdateCanvases();
            foreach(var selectable in Selectable.allSelectablesArray)
            {
                if(selectable==null||!selectable.isActiveAndEnabled||!selectable.IsInteractable())continue;
                var canvas=selectable.GetComponentInParent<Canvas>();
                if(canvas==null||!canvas.isActiveAndEnabled||canvas.targetDisplay!=0||canvas.renderMode==RenderMode.WorldSpace)continue;
                Rect bounds=ScreenBounds(selectable.GetComponent<RectTransform>(),canvas);
                if(bounds.width<=0||bounds.height<=0||!bounds.Overlaps(new Rect(0,0,Screen.width,Screen.height)))continue;
                Vector2 point=bounds.center;bool visible=Matches(selectable,point);
                if(!visible)
                {
                    float insetX=Mathf.Min(4,bounds.width*.25f),insetY=Mathf.Min(4,bounds.height*.25f);
                    foreach(var candidatePoint in new[]{new Vector2(bounds.xMin+insetX,bounds.yMin+insetY),new Vector2(bounds.xMax-insetX,bounds.yMin+insetY),
                        new Vector2(bounds.xMin+insetX,bounds.yMax-insetY),new Vector2(bounds.xMax-insetX,bounds.yMax-insetY)})
                        if(Matches(selectable,candidatePoint)){point=candidatePoint;visible=true;break;}
                }
                if(!visible)continue;
                candidates.Add(selectable);candidateBounds.Add(bounds);candidatePoints.Add(point);
            }
        }
        private bool Matches(Selectable selectable,Vector2 point)
        {
            var events=EventSystem.current;if(events==null)return false;
            hits.Clear();events.RaycastAll(new PointerEventData(events){position=point},hits);
            return hits.Count>0&&hits[0].gameObject.GetComponentInParent<Selectable>()==selectable;
        }
        private Rect ScreenBounds(RectTransform rect,Canvas canvas)
        {
            rect.GetWorldCorners(corners);
            var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera;
            Vector2 min=RectTransformUtility.WorldToScreenPoint(camera,corners[0]);
            Vector2 max=RectTransformUtility.WorldToScreenPoint(camera,corners[2]);
            return Rect.MinMaxRect(min.x,min.y,max.x,max.y);
        }
        public bool Confirm(Vector2 raw)
        {
            RefreshFocus();
            if(mfd)
            {
                bool valid=hasFocus&&lower.TryGetFocusedTarget(out _);Record("confirm",raw,0,valid);
                if(valid){lower.ActivateFocus();lower.RenderNow();RefreshFocus();}
                return valid;
            }
            int index=selected!=null?candidates.IndexOf(selected):-1;
            bool submit=index>=0&&ExecuteEvents.CanHandleEvent<ISubmitHandler>(selected.gameObject);
            bool click=index>=0&&ExecuteEvents.CanHandleEvent<IPointerClickHandler>(selected.gameObject);
            Record("confirm",raw,0,submit||click);
            if(submit)ExecuteEvents.Execute(selected.gameObject,new BaseEventData(EventSystem.current),ExecuteEvents.submitHandler);
            else if(click)ExecuteEvents.Execute(selected.gameObject,new PointerEventData(EventSystem.current){
                position=candidatePoints[index],button=PointerEventData.InputButton.Left},ExecuteEvents.pointerClickHandler);
            return submit||click;
        }
        private bool ExternalPhysicalPointer()
        {
            if(lower==null||lower.ExternalCursorRoot==null||session.Screen!=FlightScreen.Flying)return false;
#if UNITY_EDITOR
            var window=UnityEditor.EditorWindow.focusedWindow;var property=window?.GetType().GetProperty("targetDisplay");
            return window!=null&&window.GetType().FullName=="UnityEditor.GameView"&&property!=null&&property.GetValue(window)is int index&&index==lower.ExternalDisplayIndex;
#else
            return Display.RelativeMouseAt(Input.mousePosition).z!=0;
#endif
        }
        private void EnsureLog()
        {
            if(log!=null||logFailed||session?.Input==null)return;
            try
            {
                string directory=Path.Combine(FlightSimOutputPaths.RootDirectory,"HatInteraction",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,6));
                log=new HatInteractionLog(directory,HatHardwareReport.Capture(session.Input),()=>Time.realtimeSinceStartupAsDouble);
            }
            catch(Exception e){DisableLog(e);}
        }
        private void Record(string kind,Vector2 raw,float delta=0,bool handled=false)
        {
            try
            {
                log?.Record(kind,"hat_focus",loggedScreen.ToString(),external&&lower!=null?lower.ExternalDisplayIndex:0,
                    mfd?"mfd_2048x1024_bottom_left":"screen_bottom_left",raw,
                    session.Input.DisplayHeld(DisplayAction.Confirm),session.Input.DisplayHeld(DisplayAction.Back),
                    Position,delta,pathDistance,repeat.Corrections,focusId,FocusBounds,handled,FocusSteps);
            }
            catch(Exception e){DisableLog(e);}
        }
        private void DisableLog(Exception error)
        {
            try{log?.Dispose();}catch{}
            log=null;logFailed=true;Debug.LogWarning("HAT 交互日志停止："+error.Message);
        }
        private static string TargetPath(Transform target)
        {
            string path=target.name;while(target.parent!=null){target=target.parent;path=target.name+"/"+path;}return path;
        }
        public void RecordExternalDirect(Vector2 pixel,string mode,string id,Rect bounds,bool handled,string kind="confirm")
        {
            EnsureLog();
            try{log?.Record(kind,mode,session.Screen.ToString(),lower.ExternalDisplayIndex,"mfd_2048x1024_bottom_left",
                Vector2.zero,false,false,new Vector2(pixel.x,1024-pixel.y),0,0,0,id,new Rect(bounds.x,1024-bounds.yMax,bounds.width,bounds.height),handled);}
            catch(Exception e){DisableLog(e);}
        }
        private void RecordDirect(Vector2 point,string mode,string kind="confirm")
        {
            EnsureLog();Rect bounds=default;string id="";bool handled=false;var events=EventSystem.current;
            if(events!=null)
            {
                hits.Clear();events.RaycastAll(new PointerEventData(events){position=point},hits);
                var target=hits.Count>0?hits[0].gameObject.GetComponentInParent<Selectable>():null;
                if(target!=null&&target.IsInteractable()){id=TargetPath(target.transform);bounds=ScreenBounds(target.GetComponent<RectTransform>(),target.GetComponentInParent<Canvas>());handled=true;}
            }
            if(!handled&&lower!=null&&lower.TryCursorPoint(point,out var pixel))
            {handled=lower.TryCursorTarget(pixel,out id,out bounds);if(!lower.TryCursorScreenBounds(bounds,out bounds))bounds=default;}
            try{log?.Record(kind,mode,session.Screen.ToString(),0,"screen_bottom_left",Vector2.zero,false,false,point,0,0,0,id,bounds,handled);}
            catch(Exception e){DisableLog(e);}
        }
        private void OnDisable()
        {
            if(session!=null)Record("session_end",Vector2.zero);
            if(session?.Input!=null)session.Input.InterfaceCursorActive=false;
            if(frame!=null)frame.gameObject.SetActive(false);
            try{log?.Dispose();}catch(Exception e){Debug.LogWarning(e.Message);}log=null;
        }
    }
}

