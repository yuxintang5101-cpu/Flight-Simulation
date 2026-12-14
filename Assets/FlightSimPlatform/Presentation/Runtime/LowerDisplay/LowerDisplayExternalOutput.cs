using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace FlightSim.Platform.Presentation.LowerDisplay
{
    // Created and polled by LowerDisplayController; no second simulation or EventSystem.
    public sealed class LowerDisplayExternalOutput : MonoBehaviour
    {
        private LowerDisplayController owner;
        private Canvas canvas;
        private RectTransform imageRect;
        private int displayIndex;
        private int suppressMouseThroughFrame = -1;
        private bool ready;
        public bool IsReady => ready;
        public RectTransform CursorRoot => ready ? imageRect : null;
        public int DisplayIndex => displayIndex;
        public bool PointerContext { get; private set; }
#if UNITY_EDITOR
        [SerializeField] private bool logEditorClicks = true;
        private bool editorLoggedReady;
#endif

        public void Initialize(LowerDisplayController controller, int index)
        {
            owner = controller;
            displayIndex = index;
            if (index <= 0 || index > 7)
            {
                Debug.LogWarning("Lower display index must be between 1 and 7.");
                return;
            }
#if !UNITY_EDITOR
            if (index >= Display.displays.Length)
            {
                Debug.LogWarning("External lower display unavailable; using cockpit/F6 display.");
                return;
            }

            var display = Display.displays[index];
            if (!display.active) display.Activate();
#else
            // Editor Game views represent virtual displays, not connected monitors.
            // A clear-only camera also prevents the 'No cameras rendering' overlay.
            var cameraObject = new GameObject("Lower Display Editor Preview Camera", typeof(Camera));
            cameraObject.transform.SetParent(transform, false);
            var previewCamera = cameraObject.GetComponent<Camera>();
            previewCamera.targetDisplay = index;
            previewCamera.cullingMask = 0;
            previewCamera.clearFlags = CameraClearFlags.SolidColor;
            previewCamera.backgroundColor = Color.black;
            previewCamera.allowHDR = false;
            previewCamera.allowMSAA = false;
#endif
            var root = new GameObject("External Lower Display", typeof(RectTransform), typeof(Canvas));
            root.transform.SetParent(transform, false);
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.targetDisplay = index;
            canvas.sortingOrder = 450;
            canvas.enabled = false;

            var background = new GameObject("Black Background", typeof(RectTransform), typeof(Image));
            background.transform.SetParent(root.transform, false);
            var bgRect = background.GetComponent<RectTransform>();
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = bgRect.offsetMax = Vector2.zero;
            background.GetComponent<Image>().color = Color.black;
            background.GetComponent<Image>().raycastTarget = false;

            var image = new GameObject("Live Lower Display", typeof(RectTransform), typeof(RawImage));
            image.transform.SetParent(root.transform, false);
            imageRect = image.GetComponent<RectTransform>();
            imageRect.anchorMin = imageRect.anchorMax = imageRect.pivot = new Vector2(.5f, .5f);
            image.GetComponent<RawImage>().texture = owner.DisplayTexture;
            image.GetComponent<RawImage>().raycastTarget = false;
#if UNITY_EDITOR
            var fit = image.AddComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fit.aspectRatio = 2f;
            Debug.Log("[LowerDisplay] Editor input v2 ready. Open a second Game view and select Display " + (index + 1) + ".");
#endif
            ready = true;
        }

        // True means the primary cockpit must not interpret this frame's mouse input.
        public bool ProcessInput(bool flying)
        {
            PointerContext = false;
            if (!ready) return false;
            canvas.enabled = flying;
#if UNITY_EDITOR
            bool focused = IsExternalGameViewFocused();
            if (!flying || !focused) return false;
            PointerContext = true;
            if (!editorLoggedReady)
            {
                Debug.Log("[LowerDisplay] Display " + (displayIndex + 1) + " Game focused; input polling active.");
                editorLoggedReady = true;
            }
            // Read Game-view input in the owner's Update, as the original cockpit did.
            // Touch-generated mouse presses must not activate the same button twice.
            bool touchClicked = false;
            for (int i = 0; i < Input.touchCount; i++)
            {
                var touch = Input.GetTouch(i);
                suppressMouseThroughFrame = Time.frameCount + 1;
                if (!touchClicked && touch.phase == UnityEngine.TouchPhase.Began)
                {
                    EditorClick(touch.position, "touch");
                    touchClicked = true;
                }
                else if (TryMapEditorPoint(touch.position, out var samplePixel))
                    owner.RecordDirectInteraction(samplePixel, "touch", touch.phase == UnityEngine.TouchPhase.Ended || touch.phase == UnityEngine.TouchPhase.Canceled ? "release" : "sample");
            }
            if (Time.frameCount > suppressMouseThroughFrame && Input.GetMouseButtonDown(0))
                EditorClick(Input.mousePosition, "mouse");
            if (Mathf.Abs(Input.mouseScrollDelta.y) > .01f &&
                TryMapEditorPoint(Input.mousePosition, out var unused))
                owner.Apply(Input.mouseScrollDelta.y > 0 ? MfdOperation.ZoomIn : MfdOperation.ZoomOut, 0);
            return true;
#else
            if (!flying) return false;

            var display = Display.displays[displayIndex];
            float width = display.renderingWidth;
            float height = display.renderingHeight;
            if (width <= 0 || height <= 0) return false;
            float scale = Mathf.Min(width / 2048f, height / 1024f);
            imageRect.sizeDelta = new Vector2(2048, 1024) * scale;
            var content = new Rect((width - 2048 * scale) * .5f,
                (height - 1024 * scale) * .5f, 2048 * scale, 1024 * scale);

            // Block touch-generated legacy mouse input, including the release frame.
            // Only the first new contact per frame can activate a control.
            bool clicked = false;
            foreach (var device in InputSystem.devices)
            {
                if (!(device is Touchscreen screen)) continue;
                foreach (var touch in screen.touches)
                {
                    if (!touch.press.isPressed && !touch.press.wasPressedThisFrame &&
                        !touch.press.wasReleasedThisFrame) continue;
                    suppressMouseThroughFrame = Time.frameCount + 1;
                    if (touch.displayIndex.ReadValue() != displayIndex) continue;
                    if (!touch.press.wasPressedThisFrame && TryMap(touch.position.ReadValue(), content, out var samplePixel))
                        owner.RecordDirectInteraction(samplePixel, "touch", touch.press.wasReleasedThisFrame ? "release" : "sample");
                    if (!clicked && touch.press.wasPressedThisFrame &&
                        TryMap(touch.position.ReadValue(), content, out var pixel))
                    {
                        owner.RecordDirectInteraction(pixel, "touch"); owner.Click(pixel);
                        clicked = true;
                    }
                }
            }

            if (Time.frameCount <= suppressMouseThroughFrame) return true;

            // Windows standalone mouse fallback, also useful for testing without touch.
            Vector3 pointer = Display.RelativeMouseAt(Input.mousePosition);
            if ((int)pointer.z == displayIndex)
            {
                if (TryMap(new Vector2(pointer.x, pointer.y), content, out var pixel))
                {
                    if (Input.GetMouseButtonDown(0)) { owner.RecordDirectInteraction(pixel, "mouse"); owner.Click(pixel); }
                    if (Mathf.Abs(Input.mouseScrollDelta.y) > .01f)
                        owner.Apply(Input.mouseScrollDelta.y > 0 ? MfdOperation.ZoomIn : MfdOperation.ZoomOut, 0);
                }
                PointerContext = true;
                return true; // Includes letterbox bars: never steer the plane from here.
            }
            return pointer.z != 0;
#endif
        }

#if UNITY_EDITOR
        private void EditorClick(Vector2 point, string source)
        {
            bool inside = TryMapEditorPoint(point, out var pixel);
            if (inside) owner.RecordDirectInteraction(pixel, source);
            bool handled = inside && owner.Click(pixel);
            if (logEditorClicks)
                Debug.Log("[LowerDisplay] " + source + " point=" + point +
                    " inside=" + inside + " pixel=" + pixel + " handled=" + handled +
                    " targets=" + owner.HitCount + " imageRect=" + imageRect.rect);
        }

        private bool TryMapEditorPoint(Vector2 point, out Vector2 pixel)
        {
            pixel = default;
            Canvas.ForceUpdateCanvases();
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                imageRect, point, null, out var local)) return false;
            Rect rect = imageRect.rect;
            if (rect.width <= 0 || rect.height <= 0 || !rect.Contains(local)) return false;
            pixel = new Vector2((local.x - rect.xMin) / rect.width * 2048f,
                (rect.yMax - local.y) / rect.height * 1024f);
            return true;
        }

        private bool IsExternalGameViewFocused()
        {
            var window = UnityEditor.EditorWindow.focusedWindow;
            if (window == null || window.GetType().FullName != "UnityEditor.GameView") return false;
            var property = window.GetType().GetProperty("targetDisplay",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
            return property != null && property.GetValue(window) is int index && index == displayIndex;
        }
#endif

        private static bool TryMap(Vector2 point, Rect content, out Vector2 pixel)
        {
            pixel = default;
            if (!content.Contains(point)) return false;
            pixel = new Vector2((point.x - content.x) / content.width * 2048f,
                (1f - (point.y - content.y) / content.height) * 1024f);
            return true;
        }
    }
}
