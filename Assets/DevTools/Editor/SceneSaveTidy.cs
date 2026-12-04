using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wirenook.DevTools
{
    /// <summary>
    /// Keeps the build framework's hidden object out of every scene file.
    ///
    /// Development tooling for this project, under Assets/ so that no
    /// package ships it; the avatar repository keeps its own copy in
    /// net.wirenook.cass.
    ///
    /// NDMF puts an object of its own ("nadena.dev.ndmf__Activator") in
    /// every scene it sees open, hidden from the hierarchy but not from the
    /// file, and makes it again whenever the scene opens. So any save, by
    /// the SDK, a script or Ctrl+S, writes it into a committed scene, and
    /// putting the file back makes Unity stop and ask what to do about a
    /// scene changed behind its back. For the length of each save it is
    /// marked as not to be saved, and then put back as it was; NDMF loses
    /// nothing, since it makes the object again on every open.
    /// </summary>
    [InitializeOnLoad]
    public static class SceneSaveTidy
    {
        public const string Prefix = "nadena.dev.ndmf";

        private static readonly Dictionary<GameObject, HideFlags> Passing = new Dictionary<GameObject, HideFlags>();

        static SceneSaveTidy()
        {
            EditorSceneManager.sceneSaving += (scene, path) => Hide(scene);
            EditorSceneManager.sceneSaved += Restore;
        }

        private static void Hide(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects().Where(root => root.name.StartsWith(Prefix, StringComparison.Ordinal)))
            {
                if (!Passing.ContainsKey(root)) Passing[root] = root.hideFlags;
                root.hideFlags |= HideFlags.DontSaveInEditor;
            }
        }

        private static void Restore(Scene scene)
        {
            foreach (var root in Passing.Keys.Where(root => root != null && root.scene == scene).ToList())
            {
                root.hideFlags = Passing[root];
                Passing.Remove(root);
            }

            // Anything left belongs to a scene that has gone away meanwhile.
            foreach (var gone in Passing.Keys.Where(root => root == null).ToList()) Passing.Remove(gone);
        }
    }
}
