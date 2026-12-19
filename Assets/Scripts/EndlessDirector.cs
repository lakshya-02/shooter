using System.Collections;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using TMPro;
using UnityEngine;
using UnityEngine.AI;

namespace ShooterMR
{
    public sealed class EndlessDirector : MonoBehaviour
    {
        [SerializeField] private GameObject creaturePrefab;
        [Header("Round")]
        [SerializeField, Min(1f)] private float roundSeconds = 180f;
        [Header("Scene-authored UI (this script creates no UI)")]
        [SerializeField] private TMP_Text scoreText;
        [SerializeField] private TMP_Text missesText;
        [SerializeField] private TMP_Text remindersText;
        [SerializeField] private TMP_Text timerText;
        [SerializeField] private TMP_Text banterText;
        [SerializeField] private TMP_Text accuracyText;
        [SerializeField] private TMP_Text comboText;
        [SerializeField] private GameObject resultsPanel;
        [SerializeField] private TMP_Text resultsText;
        [SerializeField] private Color normalTimeColor = new(0.36f, 0.9f, 1f);
        [SerializeField] private Color warningTimeColor = new(1f, 0.75f, 0.25f);
        [SerializeField] private Color urgentTimeColor = new(1f, 0.35f, 0.3f);

        private readonly HashSet<CreatureTarget> _active = new();
        private NavMeshPath _path;
        private MRUKRoom _room;
        private Vector3 _entryPoint;
        private Transform _head;
        private NavMeshQueryFilter _navigation;
        private Coroutine _spawnLoop;
        private float _remaining, _resetHeld;
        private bool _resetLatched;
        private bool _focused = true;
        private int _shownSeconds = -1;
        private int _score, _hits, _misses, _shots, _combo;

        public bool IsPlaying { get; private set; }
        public float RemainingSeconds => _remaining;
        public int Score => _score;
        public int Hits => _hits;
        public int Misses => _misses;
        public int AgentTypeId => _navigation.agentTypeID;
        public float SpawnInterval => Mathf.Max(0.65f, 2f - (_hits / 10) * 0.15f);
        public int ActiveLimit => Mathf.Min(8, 3 + _hits / 10);
        private bool CanAdvance => _focused || (Application.isEditor && _room != null && !_room.IsLocal);

        private void Awake() => _path = new NavMeshPath();

        public static bool HasUsableRoom(MRUKRoom room) => room != null &&
            room.Anchor.Uuid != System.Guid.Empty && room.FloorAnchors.Count > 0;

        public void Begin(MRUKRoom room, Vector3 entryPoint, Transform head, int agentTypeId)
        {
            Stop();
            _room = room;
            _entryPoint = entryPoint;
            _head = head;
            _navigation = new NavMeshQueryFilter { agentTypeID = agentTypeId, areaMask = NavMesh.AllAreas };
            RestartRun();
        }

        public void Stop()
        {
            IsPlaying = false;
            if (_spawnLoop != null) StopCoroutine(_spawnLoop);
            _spawnLoop = null;
            foreach (CreatureTarget creature in _active)
                if (creature != null) Destroy(creature.gameObject);
            _active.Clear();
        }

        private void Update()
        {
            if (!HasUsableRoom(_room) || _head == null)
            {
                if (IsPlaying) Stop();
                _room = null;
                return;
            }
            if (!CanAdvance || _room == null) return;
            bool held = OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.RTouch) ||
                        OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.LTouch);
            if (!held) { _resetHeld = 0f; _resetLatched = false; }
            else if (!_resetLatched)
            {
                _resetHeld += Time.deltaTime;
                if (_resetHeld >= 1f) { _resetLatched = true; RestartRun(); }
            }
            if (!IsPlaying) return;
            _remaining = Mathf.Max(0f, _remaining - Time.deltaTime);
            UpdateTimer();
            if (_remaining <= 0f) FinishRun();
        }

        public void RegisterShot()
        {
            if (!IsPlaying) return;
            _shots++;
            UpdateHud();
        }

        public void RegisterHit(CreatureTarget creature)
        {
            if (creature == null || !IsPlaying || !_active.Remove(creature)) return;
            _hits++;
            _combo++;
            _score += 100;
            UpdateHud();
        }

        public void RegisterMiss(CreatureTarget creature)
        {
            if (creature == null || !IsPlaying || !_active.Remove(creature)) return;
            _misses++;
            _combo = 0;
            UpdateHud();
        }

        public bool TryGetSafeFloorPoint(Vector3 fromPosition, Vector3 avoidPosition, out Vector3 point)
        {
            point = default;
            if (!IsPlaying || !HasUsableRoom(_room)) return false;
            LabelFilter floorOnly = new(MRUKAnchor.SceneLabels.FLOOR, MRUKAnchor.ComponentType.Plane);
            for (int attempt = 0; attempt < 16; attempt++)
            {
                if (!_room.GenerateRandomPositionOnSurface(MRUK.SurfaceType.FACING_UP, 0.2f,
                        floorOnly, out Vector3 candidate, out _)) continue;
                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 0.35f, _navigation) ||
                    !IsSafe(hit.position, avoidPosition)) continue;
                if (!NavMesh.CalculatePath(fromPosition, hit.position, _navigation, _path) ||
                    _path.status != NavMeshPathStatus.PathComplete) continue;
                point = hit.position;
                return true;
            }
            return false;
        }

        private bool IsSafe(Vector3 point, Vector3 head)
        {
            return HasUsableRoom(_room) && Vector3.ProjectOnPlane(point - head, Vector3.up).sqrMagnitude >= 1.2f * 1.2f &&
                   _room.IsPositionInRoom(point) && !_room.IsPositionInSceneVolume(point, 0.15f);
        }

        private IEnumerator SpawnLoop()
        {
            while (IsPlaying)
            {
                _active.RemoveWhere(creature => creature == null);
                if (CanAdvance && _head != null && _active.Count < ActiveLimit && IsSafe(_entryPoint, _head.position) &&
                    TryGetSafeFloorPoint(_entryPoint, _head.position, out _))
                {
                    GameObject instance = Instantiate(creaturePrefab, _entryPoint, Quaternion.identity);
                    CreatureTarget creature = instance.GetComponent<CreatureTarget>();
                    if (creature != null && creature.Initialize(this, _entryPoint, _head))
                        _active.Add(creature);
                    else Destroy(instance);
                }
                yield return new WaitForSeconds(SpawnInterval);
            }
        }

        public void RestartRun()
        {
            if (!HasUsableRoom(_room) || _head == null || creaturePrefab == null) return;
            SaveBest();
            Stop();
            _score = _hits = _misses = _shots = _combo = 0;
            _remaining = roundSeconds;
            _shownSeconds = -1;
            if (resultsPanel != null) resultsPanel.SetActive(false);
            IsPlaying = true;
            UpdateTimer();
            UpdateHud();
            _spawnLoop = StartCoroutine(SpawnLoop());
        }

        private void FinishRun()
        {
            SaveBest();
            Stop();
            if (resultsPanel != null) resultsPanel.SetActive(true);
            if (resultsText != null)
                resultsText.text = $"TIME'S UP!\n{_score:N0} POINTS  |  {_hits} HITS\n{GetBanter()}\nHold B or Y to go again";
            UpdateHud();
            Debug.Log($"[ShooterMR] Round finished: {_score} points, {_hits} hits, {_shots} shots, {_misses} escapes.");
        }

        private void UpdateTimer()
        {
            int seconds = Mathf.CeilToInt(_remaining);
            if (seconds == _shownSeconds) return;
            _shownSeconds = seconds;
            if (timerText == null) return;
            timerText.text = $"{seconds / 60:00}:{seconds % 60:00}";
            timerText.color = seconds <= 30 ? urgentTimeColor : seconds <= 60 ? warningTimeColor : normalTimeColor;
        }

        private string GetBanter()
        {
            if (_shots < 5) return "SPHERES HAVE NO HANDS. YOU GOT THIS.";
            float accuracy = (float)_hits / _shots;
            if (accuracy >= 0.75f && _hits >= 5) return "GALACTIC SHOW-OFF!";
            if (accuracy >= 0.5f) return "OKAY, SPACE COWBOY!";
            if (accuracy >= 0.25f) return "NEED AN EXTRA EYE?";
            return "SKILL ISSUE. BLAME THE ALIENS.";
        }

        private void UpdateHud()
        {
            if (scoreText != null) scoreText.text = $"SCORE  {_score:N0}";
            if (missesText != null) missesText.text = $"ESCAPED  {_misses}";
            if (accuracyText != null) accuracyText.text = _shots == 0 ? "ACCURACY  --" : $"ACCURACY  {100f * _hits / _shots:0}%";
            if (comboText != null) comboText.text = $"STREAK  {_combo}";
            if (banterText != null) banterText.text = (IsPlaying ? "" : "TIME'S UP!  ") + GetBanter();
            if (remindersText != null)
                remindersText.text = $"BEST  {Mathf.Max(PlayerPrefs.GetInt("ShooterMR.BestScore"), _score):N0}  |  Hold B / Y to restart";
        }

        private void SaveBest()
        {
            if (_score <= PlayerPrefs.GetInt("ShooterMR.BestScore")) return;
            PlayerPrefs.SetInt("ShooterMR.BestScore", _score);
            PlayerPrefs.Save();
        }
        private void OnApplicationFocus(bool focused) { _focused = focused; _resetHeld = 0f; }
        private void OnApplicationPause(bool paused) { _focused = !paused; if (paused) SaveBest(); }
        private void OnDisable() { SaveBest(); Stop(); }
    }
}
