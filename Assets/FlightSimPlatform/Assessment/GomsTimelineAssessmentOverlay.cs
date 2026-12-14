using UnityEngine;

namespace FlightSim.Platform.Assessment
{
    [DisallowMultipleComponent]
    public sealed class GomsTimelineAssessmentOverlay : MonoBehaviour
    {
        private static readonly string[] Lanes =
        {
            "Interaction", "Perception", "Cognition", "Motor Hand", "Motor Eye", "Motor Speech", "System"
        };

        private bool visible = true;
        private bool compact = true;
        private bool positioned;
        private GomsRealtimeAssessment assessment;
        private Rect windowRect = new Rect(18f, 18f, 460f, 112f);
        private GUIStyle windowStyle;
        private GUIStyle titleStyle;
        private GUIStyle bodyStyle;
        private GUIStyle smallStyle;
        private GUIStyle goodStyle;
        private GUIStyle warningStyle;
        private GUIStyle currentStyle;
        private GUIStyle laneStyle;
        private Texture2D windowTexture;
        private Texture2D gridTexture;
        private Texture2D progressBackTexture;
        private Texture2D progressFillTexture;
        private Texture2D interactionTexture;
        private Texture2D perceptionTexture;
        private Texture2D cognitionTexture;
        private Texture2D handTexture;
        private Texture2D eyeTexture;
        private Texture2D speechTexture;
        private Texture2D systemTexture;
        private Texture2D warningTexture;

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
            Destroy(windowTexture);
            Destroy(gridTexture);
            Destroy(progressBackTexture);
            Destroy(progressFillTexture);
            Destroy(interactionTexture);
            Destroy(perceptionTexture);
            Destroy(cognitionTexture);
            Destroy(handTexture);
            Destroy(eyeTexture);
            Destroy(speechTexture);
            Destroy(systemTexture);
            Destroy(warningTexture);
        }

        private void OnGUI()
        {
            if (!visible || assessment == null) return;
            EnsureStyles();
            float maxWidth = Mathf.Max(420f, Screen.width - 36f);
            windowRect.width = Mathf.Min(compact ? 460f : 930f, maxWidth);
            windowRect.height = compact ? 112f : 515f;
            if (!positioned)
            {
                windowRect.x = 18f;
                windowRect.y = Mathf.Max(18f, Screen.height - windowRect.height - 64f);
                positioned = true;
            }
            windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, Screen.width - windowRect.width));
            windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, Screen.height - windowRect.height));
            windowRect = GUI.Window(GetInstanceID(), windowRect, DrawWindow, string.Empty, windowStyle);
        }

        private void DrawWindow(int id)
        {
            GUI.Label(new Rect(16f, 10f, windowRect.width - 32f, 34f), "GOMS 实时任务评估", titleStyle);
            if (GUI.Button(new Rect(windowRect.width - 168f, 10f, 70f, 28f), compact ? "详情" : "收起"))
            {
                compact = !compact;
                if (!compact) windowRect.y = Mathf.Min(windowRect.y, 100f);
            }
            if (GUI.Button(new Rect(windowRect.width - 92f, 10f, 70f, 28f), "重置")) assessment.ResetSession();
            if (compact)
            {
                GUI.DrawTexture(new Rect(18f, 48f, windowRect.width - 36f, 10f), progressBackTexture);
                GUI.DrawTexture(new Rect(18f, 48f, (windowRect.width - 36f) * assessment.CompletionRatio, 10f), progressFillTexture);
                string recent = assessment.HasLastAction ? assessment.LastAction.Action : "等待输入";
                GUI.Label(new Rect(18f, 62f, windowRect.width - 36f, 40f),
                    $"已记录 {assessment.RecordedActionCount} 次  ·  任务 {assessment.CompletedRequired}/{assessment.RequiredCount}\n最近：{recent}   ·   F7 隐藏", bodyStyle);
            }
            else
            {
                GUI.Label(new Rect(18f, 43f, windowRect.width - 36f, 24f),
                    $"{assessment.Config.displayName}   模型 {assessment.Config.modelVersion}   已记录 {assessment.RecordedActionCount} 次   F7 显示/隐藏", smallStyle);
            }

            if (!compact)
            {
                DrawSummary(new Rect(18f, 70f, windowRect.width - 36f, 58f));
                DrawTimeline(new Rect(18f, 136f, windowRect.width - 36f, 250f));
                DrawSteps(new Rect(18f, 396f, windowRect.width - 36f, 82f));
                DrawLastAction(new Rect(18f, 480f, windowRect.width - 36f, 26f));
            }
            GUI.DragWindow(new Rect(0f, 0f, windowRect.width - 180f, 62f));
        }

        private void DrawSummary(Rect area)
        {
            GUI.DrawTexture(new Rect(area.x, area.y, area.width, 14f), progressBackTexture);
            GUI.DrawTexture(new Rect(area.x, area.y, area.width * assessment.CompletionRatio, 14f), progressFillTexture);
            GUI.Label(new Rect(area.x, area.y + 18f, area.width, 22f),
                $"完成 {assessment.CompletedRequired}/{assessment.RequiredCount}   试运行分 {assessment.TrialScore:0}   实际 {assessment.ActualElapsedS:0.00}s   GOMS预测 {assessment.PredictedElapsedS:0.00}s",
                bodyStyle);
            GUI.Label(new Rect(area.x, area.y + 40f, area.width, 18f),
                $"拒绝 {assessment.RejectedCount}   乱序 {assessment.OutOfSequenceCount}   时间参数可在 GomsAssessmentConfig.json 修改",
                smallStyle);
        }

        private void DrawTimeline(Rect area)
        {
            const float labelWidth = 104f;
            const float axisHeight = 24f;
            float rowHeight = (area.height - axisHeight) / Lanes.Length;
            Rect chart = new Rect(area.x + labelWidth, area.y + axisHeight, area.width - labelWidth, area.height - axisHeight);
            float horizon = Mathf.Max(5f, Mathf.Ceil(assessment.PredictedElapsedS + 1f));

            GUI.Label(new Rect(area.x, area.y, labelWidth, axisHeight), "GOMS阶段", laneStyle);
            for (int second = 0; second <= Mathf.CeilToInt(horizon); second++)
            {
                float x = chart.x + chart.width * second / horizon;
                GUI.DrawTexture(new Rect(x, chart.y, 1f, chart.height), gridTexture);
                GUI.Label(new Rect(x + 2f, area.y, 42f, axisHeight), second + "s", smallStyle);
            }

            for (int lane = 0; lane < Lanes.Length; lane++)
            {
                float y = chart.y + lane * rowHeight;
                if ((lane & 1) == 1) GUI.DrawTexture(new Rect(chart.x, y, chart.width, rowHeight), gridTexture);
                GUI.Label(new Rect(area.x, y + 3f, labelWidth - 4f, rowHeight), Lanes[lane], laneStyle);
                GUI.DrawTexture(new Rect(chart.x, y + rowHeight - 1f, chart.width, 1f), gridTexture);
            }

            for (int i = 0; i < assessment.Timeline.Count; i++)
            {
                GomsTimelineEntry entry = assessment.Timeline[i];
                DrawBar(chart, rowHeight, horizon, 0, entry.StartS, entry.EndS, entry.Label, interactionTexture);
                for (int j = 0; j < entry.Segments.Count; j++)
                {
                    GomsTimelineSegment segment = entry.Segments[j];
                    int lane = LaneIndex(segment.Phase);
                    DrawBar(chart, rowHeight, horizon, lane, segment.StartS, segment.EndS, ShortPhase(segment.Phase), PhaseTexture(segment.Phase));
                }
            }
        }

        private void DrawBar(Rect chart, float rowHeight, float horizon, int lane, float startS, float endS, string label, Texture2D texture)
        {
            float x = chart.x + chart.width * startS / horizon;
            float width = Mathf.Max(3f, chart.width * Mathf.Max(0.01f, endS - startS) / horizon);
            float y = chart.y + lane * rowHeight + 3f;
            Rect bar = new Rect(x, y, width, rowHeight - 6f);
            GUI.DrawTexture(bar, texture);
            if (width > 28f) GUI.Label(new Rect(bar.x + 4f, bar.y, bar.width - 6f, bar.height), label, smallStyle);
        }

        private void DrawSteps(Rect area)
        {
            float columnWidth = area.width / Mathf.Max(1, assessment.Steps.Count);
            for (int i = 0; i < assessment.Steps.Count; i++)
            {
                GomsAssessmentStepState step = assessment.Steps[i];
                GUIStyle style = step.Rejected || step.OutOfSequence ? warningStyle : step.Completed ? goodStyle : i == assessment.ExpectedIndex ? currentStyle : smallStyle;
                string marker = step.Completed ? "✓" : step.Rejected ? "!" : i == assessment.ExpectedIndex ? "▶" : "·";
                string optional = step.Config.required ? string.Empty : "\n可选";
                GUI.Label(new Rect(area.x + i * columnWidth, area.y, columnWidth - 4f, area.height),
                    $"{marker} {step.Config.label}\n{step.Config.predictedTimeS:0.00}s{optional}", style);
            }
        }

        private void DrawLastAction(Rect area)
        {
            if (!assessment.HasLastAction)
            {
                GUI.Label(area, "最近操作：等待座舱输入……", smallStyle);
                return;
            }
            GomsObservedAction action = assessment.LastAction;
            GUIStyle style = action.Accepted ? goodStyle : warningStyle;
            GUI.Label(area, $"最近操作：{action.Action} / {action.Source} / {(action.Accepted ? "接受" : "拒绝")}  {action.Message}", style);
        }

        private static int LaneIndex(string phase)
        {
            for (int i = 1; i < Lanes.Length; i++) if (Lanes[i] == phase) return i;
            return Lanes.Length - 1;
        }

        private Texture2D PhaseTexture(string phase)
        {
            switch (phase)
            {
                case "Perception": return perceptionTexture;
                case "Cognition": return cognitionTexture;
                case "Motor Hand": return handTexture;
                case "Motor Eye": return eyeTexture;
                case "Motor Speech": return speechTexture;
                case "System": return systemTexture;
                default: return warningTexture;
            }
        }

        private static string ShortPhase(string phase)
        {
            switch (phase)
            {
                case "Perception": return "P";
                case "Cognition": return "C";
                case "Motor Hand": return "MH";
                case "Motor Eye": return "ME";
                case "Motor Speech": return "MS";
                default: return "S";
            }
        }

        private void EnsureStyles()
        {
            if (windowStyle != null) return;
            windowTexture = Solid(new Color(0.025f, 0.035f, 0.045f, 0.96f));
            gridTexture = Solid(new Color(0.24f, 0.29f, 0.32f, 0.55f));
            progressBackTexture = Solid(new Color(0.11f, 0.16f, 0.18f, 1f));
            progressFillTexture = Solid(new Color(0.12f, 0.80f, 0.49f, 1f));
            interactionTexture = Solid(new Color(0.78f, 0.82f, 0.84f, 0.92f));
            perceptionTexture = Solid(new Color(0.19f, 0.68f, 0.82f, 0.94f));
            cognitionTexture = Solid(new Color(0.29f, 0.78f, 0.75f, 0.94f));
            handTexture = Solid(new Color(0.30f, 0.39f, 0.78f, 0.94f));
            eyeTexture = Solid(new Color(0.55f, 0.34f, 0.82f, 0.94f));
            speechTexture = Solid(new Color(0.76f, 0.34f, 0.67f, 0.94f));
            systemTexture = Solid(new Color(0.32f, 0.56f, 0.86f, 0.94f));
            warningTexture = Solid(new Color(0.95f, 0.36f, 0.22f, 0.94f));
            windowStyle = new GUIStyle(GUI.skin.window) { normal = { background = windowTexture }, padding = new RectOffset(10, 10, 8, 8) };
            titleStyle = Style(22, Color.white, FontStyle.Bold);
            bodyStyle = Style(15, new Color(0.90f, 0.96f, 0.98f), FontStyle.Normal);
            smallStyle = Style(12, new Color(0.72f, 0.79f, 0.82f), FontStyle.Normal);
            goodStyle = Style(13, new Color(0.28f, 1f, 0.58f), FontStyle.Normal);
            warningStyle = Style(13, new Color(1f, 0.52f, 0.28f), FontStyle.Bold);
            currentStyle = Style(13, new Color(0.30f, 0.82f, 1f), FontStyle.Bold);
            laneStyle = Style(12, new Color(0.88f, 0.92f, 0.94f), FontStyle.Normal);
        }

        private static GUIStyle Style(int size, Color color, FontStyle fontStyle)
        {
            return new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = fontStyle,
                normal = { textColor = color },
                wordWrap = true,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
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
