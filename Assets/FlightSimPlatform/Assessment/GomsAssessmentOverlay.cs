using UnityEngine;

namespace FlightSim.Platform.Assessment
{
    [DisallowMultipleComponent]
    public sealed class GomsAssessmentOverlay : MonoBehaviour
    {
        private const float PanelWidth = 430f;
        private bool visible = true;
        private GomsRealtimeAssessment assessment;
        private GUIStyle panelStyle;
        private GUIStyle titleStyle;
        private GUIStyle bodyStyle;
        private GUIStyle mutedStyle;
        private GUIStyle goodStyle;
        private GUIStyle warningStyle;
        private GUIStyle currentStyle;
        private Texture2D panelTexture;
        private Texture2D progressBackTexture;
        private Texture2D progressFillTexture;

        private void Awake()
        {
            assessment = GetComponent<GomsRealtimeAssessment>();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F7)) visible = !visible;
        }

        private void OnDestroy()
        {
            Destroy(panelTexture);
            Destroy(progressBackTexture);
            Destroy(progressFillTexture);
        }

        private void OnGUI()
        {
            if (!visible || assessment == null) return;
            EnsureStyles();
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 1.35f);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float logicalWidth = Screen.width / scale;
            Rect panel = new Rect(logicalWidth - PanelWidth - 18f, 122f, PanelWidth, CalculateHeight());
            GUILayout.BeginArea(panel, panelStyle);
            DrawHeader();
            DrawProgress();
            DrawSteps();
            DrawLastAction();
            GUILayout.EndArea();
            GUI.matrix = old;
        }

        private float CalculateHeight()
        {
            int rows = assessment.Steps == null ? 0 : Mathf.Min(assessment.Steps.Count, 8);
            return 205f + rows * 30f;
        }

        private void DrawHeader()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("GOMS 实时评估", titleStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label("F7 隐藏", mutedStyle);
            GUILayout.EndHorizontal();
            string task = assessment.Config != null ? assessment.Config.displayName : "评估任务";
            GUILayout.Label(task, bodyStyle);
            GUILayout.Space(4f);
        }

        private void DrawProgress()
        {
            Rect rect = GUILayoutUtility.GetRect(10f, 15f, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(rect, progressBackTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width * assessment.CompletionRatio, rect.height), progressFillTexture);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"完成 {assessment.CompletedRequired}/{assessment.RequiredCount}", bodyStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label($"试运行分 {assessment.TrialScore:0}", goodStyle);
            GUILayout.EndHorizontal();
            GUILayout.Label($"实际 {assessment.ActualElapsedS:0.00}s   GOMS预测 {assessment.PredictedElapsedS:0.00}s   拒绝 {assessment.RejectedCount}   乱序 {assessment.OutOfSequenceCount}", mutedStyle);
            GUILayout.Space(7f);
        }

        private void DrawSteps()
        {
            GUILayout.Label("操作步骤", bodyStyle);
            for (int i = 0; i < assessment.Steps.Count && i < 8; i++)
            {
                GomsAssessmentStepState step = assessment.Steps[i];
                bool current = i == assessment.ExpectedIndex;
                GUIStyle style = step.Rejected || step.OutOfSequence ? warningStyle : step.Completed ? goodStyle : current ? currentStyle : mutedStyle;
                string marker = step.Completed ? "✓" : step.Rejected ? "!" : current ? "▶" : "·";
                string optional = step.Config.required ? string.Empty : "（可选）";
                GUILayout.Label($"{marker} {step.Config.label}{optional}   {step.Config.predictedTimeS:0.00}s   {step.Config.operators}", style);
            }
            GUILayout.Space(7f);
        }

        private void DrawLastAction()
        {
            GUILayout.Label("最近操作", bodyStyle);
            if (!assessment.HasLastAction)
            {
                GUILayout.Label("等待座舱操作……", mutedStyle);
                return;
            }
            GomsObservedAction action = assessment.LastAction;
            GUIStyle style = action.Accepted ? goodStyle : warningStyle;
            GUILayout.Label($"{action.Action} / {action.Source} / {(action.Accepted ? "接受" : "拒绝")}", style);
            if (!string.IsNullOrEmpty(action.Message)) GUILayout.Label(action.Message, mutedStyle);
        }

        private void EnsureStyles()
        {
            if (panelStyle != null) return;
            panelTexture = Solid(new Color(0.025f, 0.055f, 0.075f, 0.94f));
            progressBackTexture = Solid(new Color(0.12f, 0.18f, 0.20f, 1f));
            progressFillTexture = Solid(new Color(0.10f, 0.78f, 0.48f, 1f));
            panelStyle = new GUIStyle(GUI.skin.box) { normal = { background = panelTexture }, padding = new RectOffset(18, 18, 14, 14) };
            titleStyle = MakeStyle(22, Color.white, FontStyle.Bold);
            bodyStyle = MakeStyle(16, new Color(0.90f, 0.96f, 0.98f), FontStyle.Normal);
            mutedStyle = MakeStyle(14, new Color(0.62f, 0.72f, 0.76f), FontStyle.Normal);
            goodStyle = MakeStyle(15, new Color(0.28f, 1f, 0.58f), FontStyle.Normal);
            warningStyle = MakeStyle(15, new Color(1f, 0.52f, 0.28f), FontStyle.Bold);
            currentStyle = MakeStyle(15, new Color(0.30f, 0.82f, 1f), FontStyle.Bold);
        }

        private static GUIStyle MakeStyle(int size, Color color, FontStyle fontStyle)
        {
            return new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = fontStyle,
                normal = { textColor = color },
                wordWrap = true,
                margin = new RectOffset(2, 2, 2, 2)
            };
        }

        private static Texture2D Solid(Color color)
        {
            Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }
    }
}
