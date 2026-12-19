using System;
using System.Collections;
using System.Threading.Tasks;
using Unity.AI.Navigation;
using Meta.XR.MRUtilityKit;
using TMPro;
using UnityEngine;
using UnityEngine.AI;

namespace ShooterMR
{
    // Minimal room-to-gameplay coordinator; placement and input remain explicit for easy debugging.
    public sealed class MRGameFlow : MonoBehaviour
    {
        public enum GameState { NeedRoomSetup, Preparing, Playing }

        [Header("Scene")]
        [SerializeField] private MRUK mruk;
        [SerializeField] private SceneNavigation sceneNavigation;
        [SerializeField] private EndlessDirector director;
        [SerializeField] private Transform centerEye;
        [SerializeField] private GameObject portalPrefab;
        [SerializeField] private OVRCameraRig cameraRig;
        [SerializeField] private GameObject editorRoomPrefab;
        [SerializeField] private bool useEditorTestRoom;
        [SerializeField, Min(1f)] private float roomLoadTimeoutSeconds = 15f;

        [Header("UI")]
        [SerializeField] private GameObject setupPanel;
        [SerializeField] private GameObject hudPanel;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private Transform uiRoot;
        [SerializeField] private TMP_Text roomInfoText;
        [SerializeField, Range(1.5f, 3f)] private float uiDistance = 2.3f;

        public GameState State { get; private set; } = GameState.NeedRoomSetup;

        private MRUKRoom _room;
        private GameObject _portal;
        private bool _navMeshReady;
        private bool _loading;
        private bool _uiPlaced;
        private Task<MRUK.LoadDeviceResult> _deviceLoad;
        private Transform _spinner;
        private int _agentTypeId;
        private Coroutine _prepareNavigation;

        private async void Start()
        {
            if (mruk == null) mruk = MRUK.Instance;
            if (cameraRig == null) cameraRig = FindFirstObjectByType<OVRCameraRig>();
            if (centerEye == null && cameraRig != null) centerEye = cameraRig.centerEyeAnchor;

            if (mruk == null || sceneNavigation == null || director == null || centerEye == null ||
                portalPrefab == null || cameraRig == null)
            {
                enabled = false;
                Debug.LogError("[ShooterMR] Scene setup is incomplete. Assign MRUK, navigation, director, camera rig and portal references.");
                return;
            }

            ConfigureController(cameraRig.leftControllerAnchor, OVRInput.Controller.LTouch);
            ConfigureController(cameraRig.rightControllerAnchor, OVRInput.Controller.RTouch);
            sceneNavigation.OnNavMeshInitialized.AddListener(OnNavMeshInitialized);
            mruk.RoomRemovedEvent.AddListener(OnRoomRemoved);
            mruk.EnableWorldLock = true;
            if (uiRoot != null) uiRoot.SetParent(null, true);
            ShowSetup("Checking your room setup...");

#if UNITY_EDITOR
            if (useEditorTestRoom && editorRoomPrefab != null)
            {
                Application.runInBackground = true;
                await LoadEditorRoom();
                return;
            }
#endif

            // Link can enter Play Mode before the headset session has input focus.
            SetStatus("Put on your headset and connect Quest Link...");
            float deadline = Time.realtimeSinceStartup + roomLoadTimeoutSeconds;
            while (!OVRManager.isHmdPresent || !OVRManager.hasVrFocus)
            {
                await Task.Delay(100);
                if (this == null) return;
                if (Time.realtimeSinceStartup >= deadline)
                {
                    ShowSetup("Headset not ready. Connect Link, put on the headset, then press Retry or A.");
                    return;
                }
            }
            await LoadDeviceRoom(false);
        }

        private void Update()
        {
            if (_spinner != null) _spinner.Rotate(0f, 0f, 35f * Time.deltaTime, Space.Self);

            if (State == GameState.NeedRoomSetup && OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch))
                RetryRoomLoad();
        }

        private void LateUpdate()
        {
            if (OVRManager.isHmdPresent && OVRManager.hasVrFocus)
                PlaceUIOnce();
#if UNITY_EDITOR
            else if (useEditorTestRoom && _room != null) PlaceUIOnce();
#endif
        }

#if UNITY_EDITOR
        private async Task LoadEditorRoom()
        {
            if (_loading) return;
            _loading = true;
            State = GameState.Preparing;
            director.Stop();
            SetSetupButtons(false);
            SetStatus("Loading test room...");
            try
            {
                var result = await mruk.LoadSceneFromPrefab(editorRoomPrefab);
                if (this == null) return;
                if (result == MRUK.LoadDeviceResult.Success) PrepareLoadedRoom();
                else ShowSetup($"Test room failed: {result}");
            }
            catch (Exception error)
            {
                if (this != null) ShowSetup("Test room loading failed. Please retry.");
                Debug.LogException(error);
            }
            finally
            {
                _loading = false;
                if (this != null) SetSetupButtons(true);
            }
        }
#endif

        private void OnDestroy()
        {
            if (mruk != null) mruk.RoomRemovedEvent.RemoveListener(OnRoomRemoved);
            if (sceneNavigation != null)
                sceneNavigation.OnNavMeshInitialized.RemoveListener(OnNavMeshInitialized);
        }

        private void OnRoomRemoved(MRUKRoom room)
        {
            if (room != _room) return;
            _room = null;
            if (_portal != null) Destroy(_portal);
            ShowSetup("Room was removed. Load or scan your room again.");
        }

        public async void RequestRoomSetup()
        {
            if (State != GameState.NeedRoomSetup || _loading) return;
#if UNITY_EDITOR
            ShowSetup("Space Setup cannot open over Link. Scan in the headset's standalone settings, reconnect Link, then press Retry.");
            await Task.CompletedTask;
            return;
#else
            State = GameState.Preparing;
            _loading = true;
            try
            {
                SetStatus("Opening Meta Space Setup...");
                bool completed = await OVRScene.RequestSpaceSetup();
                if (this == null) return;
                _loading = false;
                if (completed) await LoadDeviceRoom(false);
                else ShowSetup("Room setup was not completed. Press A to try again.");
            }
            catch (Exception error)
            {
                if (this != null) ShowSetup("Space Setup failed. Please retry.");
                Debug.LogException(error);
            }
            finally { _loading = false; }
#endif
        }

        public async void RetryRoomLoad()
        {
#if UNITY_EDITOR
            if (useEditorTestRoom && editorRoomPrefab != null)
            {
                await LoadEditorRoom();
                return;
            }
#endif
            await LoadDeviceRoom(false);
        }

        private async Task LoadDeviceRoom(bool requestCapture)
        {
            if (_loading || mruk == null) return;
            if (!OVRManager.isHmdPresent || !OVRManager.hasVrFocus)
            {
                ShowSetup("Headset not ready. Return to the app in Link, then press Retry or A.");
                return;
            }
            _loading = true;
            SetSetupButtons(false);
            State = GameState.Preparing;
            director.Stop();
            setupPanel?.SetActive(true);
            hudPanel?.SetActive(false);
            try
            {
                SetStatus("Loading your room... (up to 15 seconds)");
                if (_deviceLoad == null)
                {
                    mruk.ClearScene();
                    _deviceLoad = mruk.LoadSceneFromDevice(
                        requestCapture, true, MRUK.SceneModel.V2FallbackV1);
                }
                // A timeout does not cancel MRUK's native discovery. Never launch a second query.
                if (!await CompletesWithin(_deviceLoad, Mathf.CeilToInt(roomLoadTimeoutSeconds * 1000f)))
                {
                    if (this != null)
                        ShowSetup("Room discovery timed out. Retry checks the pending request. If it stays stuck, stop Play Mode and reconnect Link; test an APK if Link keeps failing.");
                    return;
                }
                MRUK.LoadDeviceResult result = await _deviceLoad;
                _deviceLoad = null;
                if (this == null) return;
                if (result != MRUK.LoadDeviceResult.Success)
                {
                    ShowSetup($"Room unavailable ({result}). Check the headset scan and spatial permission, then press Retry or A.");
                    return;
                }
                PrepareLoadedRoom();
            }
            catch (Exception error)
            {
                _deviceLoad = null;
                if (this != null) ShowSetup("Room loading failed. Please retry.");
                Debug.LogException(error);
            }
            finally
            {
                _loading = false;
                if (this != null) SetSetupButtons(true);
            }
        }

        private static async Task<bool> CompletesWithin(Task operation, int milliseconds)
        {
            return await Task.WhenAny(operation, Task.Delay(milliseconds)) == operation;
        }

        private void SetSetupButtons(bool interactable)
        {
            if (setupPanel == null) return;
            foreach (var button in setupPanel.GetComponentsInChildren<UnityEngine.UI.Button>(true))
                button.interactable = interactable;
        }

        private void PrepareLoadedRoom()
        {
            director.Stop();
            if (_portal != null) Destroy(_portal);
            _spinner = null;
            _room = mruk.GetCurrentRoom();
            if (!EndlessDirector.HasUsableRoom(_room) || _room.WallAnchors.Count == 0)
            {
                ShowSetup("This room has no usable floor or walls. Please rescan it.");
                return;
            }

#if UNITY_EDITOR
            if (useEditorTestRoom && !OVRManager.isHmdPresent)
            {
                Vector3 eyePosition = centerEye.position;
                eyePosition.y = _room.FloorAnchors[0].GetAnchorCenter().y + 1.6f;
                centerEye.position = eyePosition;
            }
#endif

            _uiPlaced = false;
            State = GameState.Preparing;
            _navMeshReady = false;
            SetStatus("Preparing the play space...");
            sceneNavigation.BuildSceneNavMeshForRoom(_room);
            if (!_navMeshReady) ShowSetup("No walkable floor was generated. Please rescan the room.");
        }

        private void OnNavMeshInitialized()
        {
            if (_room == null) return;
            _navMeshReady = true;
            director.Stop();
            State = GameState.Preparing;
            if (_prepareNavigation != null) StopCoroutine(_prepareNavigation);
            _prepareNavigation = StartCoroutine(FinishNavigation());
        }

        private IEnumerator FinishNavigation()
        {
            // Carving is applied on a later navigation update, not in the build callback.
            yield return null;
            yield return null;
            if (_room == null) yield break;
            if (_portal != null) Destroy(_portal);
            NavMeshSurface surface = sceneNavigation.GetComponent<NavMeshSurface>();
            if (surface == null || surface.navMeshData == null)
            {
                ShowSetup("Room navigation is unavailable. Please retry.");
                yield break;
            }
            _agentTypeId = surface.agentTypeID;

            if (!TryPlacePortal(out Vector3 entryPoint))
            {
                ShowSetup("No safe wall breach fits this room. Please rescan it.");
                yield break;
            }

            // Keep the panel at its initial readable position, not on the portal wall.
            string source = _room.IsLocal ? "SCANNED ROOM" : "TEST ROOM - NOT YOUR REAL ROOM";
            if (roomInfoText != null) roomInfoText.text = source;
            Debug.Log($"[ShooterMR] {source}: {_room.FloorAnchors.Count} floors, {_room.WallAnchors.Count} walls. Navigation ready.");

            setupPanel?.SetActive(false);
            hudPanel?.SetActive(true);
            State = GameState.Playing;
            director.Begin(_room, entryPoint, centerEye, _agentTypeId);
            _prepareNavigation = null;
        }

        private bool TryPlacePortal(out Vector3 entryPoint)
        {
            entryPoint = default;
            MRUKAnchor keyWall = _room.GetKeyWall(out _);
            if (TryPlacePortalOnWall(keyWall, out entryPoint)) return true;
            foreach (MRUKAnchor wall in _room.WallAnchors)
                if (wall != keyWall && TryPlacePortalOnWall(wall, out entryPoint)) return true;
            return false;
        }

        private bool TryPlacePortalOnWall(MRUKAnchor wall, out Vector3 entryPoint)
        {
            entryPoint = default;
            if (!WallFits(wall)) return false;

            Rect rect = wall.PlaneRect.Value;
            Vector3 wallCenter = wall.transform.TransformPoint(new Vector3(rect.center.x, rect.center.y, 0f));
            Vector3 inward = wall.transform.forward;
            if (Vector3.Dot(inward, _room.GetRoomBounds().center - wallCenter) < 0f) inward = -inward;

            Vector3 floorProbe = wallCenter + inward * 0.8f;
            floorProbe.y = _room.GetRoomBounds().min.y + 0.1f;
            if (!NavMesh.SamplePosition(floorProbe, out NavMeshHit hit, 1.5f,
                    new NavMeshQueryFilter { agentTypeID = _agentTypeId, areaMask = NavMesh.AllAreas }))
            {
                return false;
            }

            entryPoint = hit.position;
            if (_room.IsPositionInRoom(entryPoint) && !_room.IsPositionInSceneVolume(entryPoint, 0.15f))
            {
                _portal = Instantiate(portalPrefab, wallCenter + inward * 0.035f,
                    Quaternion.LookRotation(inward, Vector3.up));
                _spinner = _portal.transform.Find("Spinner");
                return true;
            }

            return false;
        }

        private static bool WallFits(MRUKAnchor wall)
        {
            return wall != null && wall.PlaneRect.HasValue &&
                   wall.PlaneRect.Value.width >= 0.9f && wall.PlaneRect.Value.height >= 0.9f;
        }

        private void PlaceUIOnce()
        {
            if (_uiPlaced || uiRoot == null || centerEye == null) return;
            Vector3 forward = Vector3.ProjectOnPlane(centerEye.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f) return;
            forward.Normalize();
            uiRoot.SetParent(null, true);
            uiRoot.SetPositionAndRotation(centerEye.position + forward * uiDistance,
                Quaternion.LookRotation(forward, Vector3.up));
            _uiPlaced = true;
        }

        private void ConfigureController(Transform anchor, OVRInput.Controller hand)
        {
            if (anchor == null) throw new InvalidOperationException($"Missing {hand} tracking anchor.");
            GunController gun = anchor.GetComponent<GunController>();
            if (gun == null) gun = anchor.gameObject.AddComponent<GunController>();
            gun.Configure(hand, anchor, director);
        }

        private void ShowSetup(string message)
        {
            if (_prepareNavigation != null) StopCoroutine(_prepareNavigation);
            _prepareNavigation = null;
            State = GameState.NeedRoomSetup;
            director?.Stop();
            setupPanel?.SetActive(true);
            hudPanel?.SetActive(false);
            SetStatus(message);
            if (roomInfoText != null) roomInfoText.text = "ROOM NOT READY";
        }

        private void SetStatus(string message)
        {
            if (statusText != null) statusText.text = message;
            Debug.Log($"[ShooterMR] {message}");
        }
    }
}
