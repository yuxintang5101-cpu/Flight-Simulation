using System.Reflection;
using FlightSim.Platform.Unity;
using FlightSim.Platform.Unity.Controls;
using UnityEngine;
using UnityEngine.UI;

namespace FlightSim.Platform.Presentation.LowerDisplay
{
    /// <summary>
    /// Add to one scene GameObject. Restores hardware focus for the external-only
    /// lower display without changing its controller, input router, or bindings.
    /// Must run before LowerDisplayController (-450) and simulation (-300).
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(-460)]
    public sealed class LowerDisplayHardwareFocusBridge : MonoBehaviour
    {
        [SerializeField] private LowerDisplayController target;
        [SerializeField] private bool logModeChanges = true;

        public bool NavigationActive => router != null && router.DisplayFocused;

        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo SessionField =
            typeof(LowerDisplayController).GetField("session", PrivateInstance);
        private static readonly FieldInfo ExternalField =
            typeof(LowerDisplayController).GetField("externalOutput", PrivateInstance);
        private static readonly FieldInfo PopupField =
            typeof(LowerDisplayController).GetField("popupRoot", PrivateInstance);

        private FlightSessionController session;
        private PilotInputRouter router;
        private LowerDisplayExternalOutput output;
        private GameObject popup;
        private Canvas popupCanvas;
        private GraphicRaycaster popupRaycaster;
        private bool previousCanvasEnabled;
        private bool previousRaycasterEnabled;
        private bool bound;
        private bool bindingErrorReported;
        private bool lastNavigationActive;
        private float nextLookup;

        private void Update()
        {
            // Cursor/controller now own focus, including external output. Do not toggle twice.
            if (FindObjectOfType<HatInterfaceCursor>() != null) { if (bound) Unbind(); return; }
            if (bound && (target == null || session == null || router == null || output == null))
                Unbind();
            if (!bound)
            {
                if (Time.unscaledTime < nextLookup) return;
                nextLookup = Time.unscaledTime + .25f;
                if (!TryBind()) return;
            }

            // The controller may enable the popup root during navigation.
            // Keep only its Canvas and raycaster disabled, preserving controller logic.
            HidePrimaryPopup();
            if (!target.isActiveAndEnabled || !output.isActiveAndEnabled || !output.IsReady ||
                session.Screen != FlightScreen.Flying)
            {
                if (router.DisplayFocused) router.SetDisplayFocus(false);
                ReportModeChange();
                return;
            }

            // The external-only controller's ToggleFocus is a no-op. Set router focus
            // before its Update so its existing navigation code can run this frame.
            if (Input.GetKeyDown(KeyCode.F6) || router.DisplayPressed(DisplayAction.ToggleFocus))
                ToggleNavigation();
            ReportModeChange();
        }

        private bool TryBind()
        {
            if (SessionField == null || ExternalField == null || PopupField == null)
            {
                if (!bindingErrorReported)
                {
                    Debug.LogError("[LowerDisplayFocus] Controller fields do not match the external-only patch. Bridge inactive.", this);
                    bindingErrorReported = true;
                }
                return false;
            }

            if (target != null) return BindTarget(target);
            foreach (var candidate in FindObjectsOfType<LowerDisplayController>())
                if (BindTarget(candidate)) return true;
            return false;
        }

        private bool BindTarget(LowerDisplayController candidate)
        {
            if (!candidate.isActiveAndEnabled) return false;
            var candidateSession = SessionField.GetValue(candidate) as FlightSessionController;
            var candidateOutput = ExternalField.GetValue(candidate) as LowerDisplayExternalOutput;
            var candidatePopup = PopupField.GetValue(candidate) as GameObject;
            if (candidateSession == null || candidateSession.Input == null ||
                candidateOutput == null || !candidateOutput.IsReady || candidatePopup == null)
                return false;

            var candidateCanvas = candidatePopup.GetComponent<Canvas>();
            if (candidateCanvas == null) return false;

            target = candidate;
            session = candidateSession;
            router = session.Input;
            output = candidateOutput;
            popup = candidatePopup;
            popupCanvas = candidateCanvas;
            popupRaycaster = popup.GetComponent<GraphicRaycaster>();
            previousCanvasEnabled = popupCanvas.enabled;
            previousRaycasterEnabled = popupRaycaster != null && popupRaycaster.enabled;
            session.DisplayRequested += OnDisplayRequested;
            bound = true;
            lastNavigationActive = router.DisplayFocused;
            HidePrimaryPopup();
            if (logModeChanges)
                Debug.Log("[LowerDisplayFocus] Bridge ready. Press the mapped display-focus button or F6 to enter/exit hardware navigation.", this);
            return true;
        }

        private void HidePrimaryPopup()
        {
            if (popupCanvas != null) popupCanvas.enabled = false;
            if (popupRaycaster != null) popupRaycaster.enabled = false;
        }

        private void OnDisplayRequested()
        {
            if (!isActiveAndEnabled || !bound || target == null ||
                !target.isActiveAndEnabled || output == null || !output.IsReady ||
                session.Screen != FlightScreen.Flying) return;
            ToggleNavigation();
            ReportModeChange();
        }

        private void ToggleNavigation()
        {
            router.SetDisplayFocus(!router.DisplayFocused);
            HidePrimaryPopup();
        }

        private void ReportModeChange()
        {
            bool active = NavigationActive;
            if (active == lastNavigationActive) return;
            lastNavigationActive = active;
            if (logModeChanges)
                Debug.Log(active
                    ? "[LowerDisplayFocus] Hardware navigation ON: POV / confirm / back / page use display bindings."
                    : "[LowerDisplayFocus] Hardware navigation OFF: shared buttons use flight bindings.", this);
        }

        private void OnDisable()
        {
            Unbind();
            nextLookup = 0;
        }

        private void Unbind()
        {
            if (!bound) return;
            if (session != null) session.DisplayRequested -= OnDisplayRequested;
            if (router != null && router.DisplayFocused) router.SetDisplayFocus(false);
            if (popup != null) popup.SetActive(false);
            if (popupCanvas != null) popupCanvas.enabled = previousCanvasEnabled;
            if (popupRaycaster != null) popupRaycaster.enabled = previousRaycasterEnabled;
            session = null;
            router = null;
            output = null;
            popup = null;
            popupCanvas = null;
            popupRaycaster = null;
            bound = false;
            lastNavigationActive = false;
        }
    }
}
