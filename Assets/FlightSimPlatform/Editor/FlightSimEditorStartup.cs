using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FlightSim.Platform.Editor
{
    /// <summary>Keep interactive launches of this project on the existing flight scene.</summary>
    [InitializeOnLoad]
    public static class FlightSimEditorStartup
    {
        private const string RestoredSessionKey = "FlightSim.MainSceneChecked";

        static FlightSimEditorStartup()
        {
            if (!Application.isBatchMode) EditorApplication.delayCall += RestoreInteractiveScene;
        }

        private static void RestoreInteractiveScene()
        {
            if (Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += RestoreInteractiveScene;
                return;
            }

            SceneAsset flightScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(PlatformAssetLayout.ScenePath);
            if (flightScene == null) return;
            SceneAsset configuredStart = EditorSceneManager.playModeStartScene;
            if (configuredStart == null || IsTestScene(AssetDatabase.GetAssetPath(configuredStart)))
                EditorSceneManager.playModeStartScene = flightScene;

            // Only repair the initial clean empty/test scene once per editor session.
            // Never replace dirty scenes, additive setups, prefab stages or user content.
            if (SessionState.GetBool(RestoredSessionKey, false)) return;
            SessionState.SetBool(RestoredSessionKey, true);
            if (PrefabStageUtility.GetCurrentPrefabStage() != null || SceneManager.sceneCount != 1) return;
            Scene active = SceneManager.GetActiveScene();
            if (!IsCleanStartupScene(active)) return;
            OpenFlightSceneWithoutRebuilding();
        }

        private static bool IsTestScene(string path)
        {
            return !string.IsNullOrEmpty(path)
                && Path.GetFileName(path).StartsWith("InitTestScene", StringComparison.Ordinal);
        }

        private static bool IsCleanStartupScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded || scene.isDirty) return false;
            if (!string.IsNullOrEmpty(scene.path) && !IsTestScene(scene.path)) return false;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.transform.childCount != 0) return false;
                bool defaultCamera = root.name == "Main Camera" && root.GetComponent<Camera>() != null;
                bool defaultLight = root.name == "Directional Light" && root.GetComponent<Light>() != null;
                if (!defaultCamera && !defaultLight) return false;
                foreach (Component component in root.GetComponents<Component>())
                    if (!(component is Transform) && !(component is Camera)
                        && !(component is AudioListener) && !(component is Light)) return false;
            }
            return true;
        }

        [MenuItem("FlightSim/Platform/Open Flight Scene")]
        public static void OpenFlightScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            OpenFlightSceneWithoutRebuilding();
        }

        private static void OpenFlightSceneWithoutRebuilding()
        {
            Scene scene = EditorSceneManager.OpenScene(PlatformAssetLayout.ScenePath, OpenSceneMode.Single);
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(scene.path);
            Debug.Log("[FlightSim] Restored existing flight scene: " + scene.path);
        }
    }
}
