using System;
using System.Collections.Generic;
using System.Reflection;
using Meta.XR.MRUtilityKit;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace ShooterMR.Editor
{
    // The old generator is retired. Scene and UI authoring now belong to the Editor.
    public static class MRPlayableSliceBuilder
    {
        [MenuItem("Tools/Shooter MR/Room Source/Editor Test Room (No Headset)")]
        public static void UseEditorTestRoom() => SetRoomSource(true);

        [MenuItem("Tools/Shooter MR/Room Source/Quest Room (Link)")]
        public static void UseQuestRoom() => SetRoomSource(false);

        private static void SetRoomSource(bool preview)
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play Mode before changing room source.");
            var flow = UnityEngine.Object.FindFirstObjectByType<MRGameFlow>();
            if (flow == null) throw new InvalidOperationException("Open MR-Game first.");
            var settings = new SerializedObject(flow);
            settings.FindProperty("useEditorTestRoom").boolValue = preview;
            settings.ApplyModifiedProperties();
            var xr = UnityEditor.XR.Management.XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);
            if (xr != null)
            {
                xr.InitManagerOnStart = !preview;
                EditorUtility.SetDirty(xr);
            }
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(flow.gameObject.scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(flow.gameObject.scene);
            AssetDatabase.SaveAssets();
        }

        [MenuItem("Tools/Shooter MR/Validate Playable Slice")]
        public static void ValidatePlayableSlice()
        {
            if (LayerMask.NameToLayer("Target") < 8) throw new InvalidOperationException("Target layer is missing.");
            MRGameFlow flow = UnityEngine.Object.FindFirstObjectByType<MRGameFlow>();
            EndlessDirector director = UnityEngine.Object.FindFirstObjectByType<EndlessDirector>();
            if (flow == null || director == null || UnityEngine.Object.FindFirstObjectByType<SceneNavigation>() == null)
                throw new InvalidOperationException("Flow, director or SceneNavigation is missing.");
            OVRCameraRig rig = UnityEngine.Object.FindFirstObjectByType<OVRCameraRig>();
            if (rig == null || rig.leftControllerAnchor == null || rig.rightControllerAnchor == null)
                throw new InvalidOperationException("Both tracked controller anchors are required.");
            RequireReferences(flow, "mruk", "sceneNavigation", "director", "centerEye", "portalPrefab", "cameraRig", "editorRoomPrefab",
                "setupPanel", "hudPanel", "statusText", "uiRoot", "roomInfoText");
            RequireReferences(director, "creaturePrefab", "timerText", "scoreText", "banterText",
                "missesText", "accuracyText", "comboText", "remindersText", "resultsPanel", "resultsText");
            Debug.Log("[ShooterMR] Scene references validated. Test tracking, input and navigation on Quest next.");
        }

        private static void RequireReferences(UnityEngine.Object target, params string[] names)
        {
            SerializedObject serialized = new(target);
            foreach (string name in names)
                if (serialized.FindProperty(name)?.objectReferenceValue == null)
                    throw new InvalidOperationException($"{target.name}: assign {name} in the Inspector.");
        }
    }

    public sealed class ControllerRoundTests
    {
        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator TestRoomNavigatesRebuildsAndKeepsUIAnchored()
        {
            UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/MR-Game.unity");
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var flow = UnityEngine.Object.FindFirstObjectByType<MRGameFlow>();
            var director = UnityEngine.Object.FindFirstObjectByType<EndlessDirector>();
            float deadline = Time.realtimeSinceStartup + 15f;
            while (!director.IsPlaying && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(director.IsPlaying, Is.True, "MRUK test room must reach gameplay without a headset.");
            var room = MRUK.Instance.GetCurrentRoom();
            var nav = UnityEngine.Object.FindFirstObjectByType<SceneNavigation>();
            int agentType = director.AgentTypeId;
            Assert.That(room.IsLocal, Is.False);
            Assert.That(nav.Obstacles.Count, Is.GreaterThan(0));
            Assert.That(UnityEngine.AI.NavMesh.CalculateTriangulation().indices.Length, Is.GreaterThan(0));
            var ui = (Transform)Get(flow, "uiRoot");
            var eye = (Transform)Get(flow, "centerEye");
            var placed = ui.position;
            Assert.That(Vector3.Distance(placed, eye.position), Is.EqualTo(2.3f).Within(0.01f));
            eye.position += Vector3.right * 0.1f;
            var origins = new Dictionary<int, Vector3>();
            bool moved = false;
            deadline = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < deadline)
            {
                foreach (var creature in UnityEngine.Object.FindObjectsByType<CreatureTarget>(FindObjectsSortMode.None))
                {
                    var agent = creature.GetComponent<UnityEngine.AI.NavMeshAgent>();
                    Assert.That(agent.isOnNavMesh, Is.True);
                    Assert.That(agent.agentTypeID, Is.EqualTo(agentType));
                    Assert.That(room.IsPositionInSceneVolume(creature.transform.position, 0.01f), Is.False,
                        "Enemy entered room furniture.");
                    int id = creature.GetInstanceID();
                    if (!origins.TryGetValue(id, out Vector3 origin)) origins[id] = creature.transform.position;
                    else if (Vector3.Distance(origin, creature.transform.position) > 0.3f &&
                             agent.pathStatus == UnityEngine.AI.NavMeshPathStatus.PathComplete) moved = true;
                }
                Assert.That(ui.position, Is.EqualTo(placed), "UI followed the player.");
                yield return null;
            }
            Assert.That(moved, Is.True, "An enemy must actually travel along a complete NavMesh path.");
            nav.BuildSceneNavMeshForRoom(room);
            Assert.That(director.IsPlaying, Is.False, "Spawning must stop while navigation rebuilds.");
            deadline = Time.realtimeSinceStartup + 5f;
            while (!director.IsPlaying && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(director.IsPlaying, Is.True);
            Assert.That(director.AgentTypeId, Is.EqualTo(agentType));
            MRUK.Instance.ClearScene();
            yield return null;
            Assert.That(director.IsPlaying, Is.False);
            Assert.That(flow.State, Is.EqualTo(MRGameFlow.GameState.NeedRoomSetup));
            Assert.That(UnityEngine.Object.FindObjectsByType<CreatureTarget>(FindObjectsSortMode.None), Is.Empty);
            flow.RetryRoomLoad();
            deadline = Time.realtimeSinceStartup + 15f;
            while (!director.IsPlaying && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(director.IsPlaying, Is.True, "Retry must also use the editor room source.");
        }

        [UnityEngine.TestTools.UnityTearDown]
        public System.Collections.IEnumerator ExitPlayModeAfterCheck()
        {
            if (EditorApplication.isPlaying) yield return new UnityEngine.TestTools.ExitPlayMode();
        }

        [Test]
        public async System.Threading.Tasks.Task RoomTimeoutDoesNotCancelPendingDiscovery()
        {
            var pending = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var method = typeof(MRGameFlow).GetMethod("CompletesWithin",
                BindingFlags.Static | BindingFlags.NonPublic);
            var timed = (System.Threading.Tasks.Task<bool>)method.Invoke(null, new object[] { pending.Task, 10 });
            Assert.That(await timed, Is.False);
            Assert.That(pending.Task.IsCompleted, Is.False);
            pending.SetResult(true);
            var retry = (System.Threading.Tasks.Task<bool>)method.Invoke(null, new object[] { pending.Task, 10 });
            Assert.That(await retry, Is.True);
        }

        [Test]
        public void PanelIsAtEyeHeightAndDoesNotFollowHead()
        {
            GameObject root = new("UI placement test");
            root.SetActive(false);
            var flow = root.AddComponent<MRGameFlow>();
            GameObject eye = new("Eye");
            GameObject panel = new("Panel");
            try
            {
                eye.transform.position = new Vector3(2f, 1.24f, 3f);
                eye.transform.rotation = Quaternion.Euler(30f, 60f, 0f);
                Set(flow, "centerEye", eye.transform);
                Set(flow, "uiRoot", panel.transform);
                Call(flow, "PlaceUIOnce");
                Vector3 placed = panel.transform.position;
                Assert.That(placed.y, Is.EqualTo(eye.transform.position.y).Within(0.001f));
                Assert.That(Vector3.Distance(placed, eye.transform.position), Is.EqualTo(2.3f).Within(0.001f));
                Assert.That(Vector3.Dot(panel.transform.forward, (placed-eye.transform.position).normalized), Is.GreaterThan(0.99f));
                eye.transform.position += Vector3.right;
                Call(flow, "PlaceUIOnce");
                Assert.That(panel.transform.position, Is.EqualTo(placed));
                Assert.That(panel.transform.parent, Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(eye);
                UnityEngine.Object.DestroyImmediate(panel);
            }
        }

        [Test]
        public void TimerShowsThreeMinutesAndWarningColors()
        {
            GameObject root = new("Timer test");
            root.SetActive(false);
            EndlessDirector director = root.AddComponent<EndlessDirector>();
            GameObject label = new("Timer", typeof(RectTransform));
            label.transform.SetParent(root.transform, false);
            var text = label.AddComponent<TMPro.TextMeshProUGUI>();
            try
            {
                Set(director, "timerText", text);
                foreach (var sample in new[] { (180f, "03:00", "normalTimeColor"),
                             (60f, "01:00", "warningTimeColor"), (30f, "00:30", "urgentTimeColor"),
                             (0f, "00:00", "urgentTimeColor") })
                {
                    Set(director, "_remaining", sample.Item1);
                    Call(director, "UpdateTimer");
                    Assert.That(text.text, Is.EqualTo(sample.Item2));
                    Assert.That(text.color, Is.EqualTo(Get(director, sample.Item3)));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        // These EditMode checks need no headset, scanned room, scene mutation or UI generation.
        [Test]
        public void DifficultyAndBanterRespectBoundaries()
        {
            GameObject root = new("Round test");
            root.SetActive(false);
            EndlessDirector director = root.AddComponent<EndlessDirector>();
            try
            {
                Assert.That(director.SpawnInterval, Is.EqualTo(2f));
                Assert.That(director.ActiveLimit, Is.EqualTo(3));
                Set(director, "_hits", 1000);
                Assert.That(director.SpawnInterval, Is.EqualTo(0.65f).Within(0.001f));
                Assert.That(director.ActiveLimit, Is.EqualTo(8));
                Set(director, "_shots", 10);
                Set(director, "_hits", 8);
                Assert.That(Call(director, "GetBanter"), Is.EqualTo("GALACTIC SHOW-OFF!"));
                Set(director, "_hits", 3);
                Assert.That(Call(director, "GetBanter"), Is.EqualTo("NEED AN EXTRA EYE?"));
                Set(director, "_hits", 0);
                Assert.That(Call(director, "GetBanter"), Is.EqualTo("SKILL ISSUE. BLAME THE ALIENS."));
                Assert.That(Get(director, "roundSeconds"), Is.EqualTo(180f));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void HitsAreIdempotentAndStoppedRoundsRejectScoring()
        {
            GameObject root = new("Score test");
            root.SetActive(false);
            EndlessDirector director = root.AddComponent<EndlessDirector>();
            CreatureTarget creature = root.AddComponent<CreatureTarget>();
            try
            {
                Assert.That(creature, Is.Not.Null);
                Assert.That(root.GetComponent<Collider>(), Is.Not.Null);
                var active = (HashSet<CreatureTarget>)Get(director, "_active");
                active.Add(creature);
                Set(director, "<IsPlaying>k__BackingField", true);
                director.RegisterHit(creature);
                director.RegisterHit(creature);
                Assert.That(director.Score, Is.EqualTo(100));
                Assert.That(director.Hits, Is.EqualTo(1));
                Assert.That(Get(director, "_combo"), Is.EqualTo(1));
                active.Add(creature);
                director.RegisterMiss(creature);
                Assert.That(director.Misses, Is.EqualTo(1));
                Assert.That(Get(director, "_combo"), Is.EqualTo(0));
                director.Stop();
                director.RegisterHit(creature);
                director.RegisterShot();
                Assert.That(director.Score, Is.EqualTo(100));
                Assert.That(Get(director, "_shots"), Is.EqualTo(0));
            }
            finally
            {
                Set(director, "_score", 0); // Do not write test scores to PlayerPrefs on cleanup.
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static object Get(object target, string field) => target.GetType()
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static void Set(object target, string field, object value) => target.GetType()
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        private static object Call(object target, string method) => target.GetType()
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    }
}
