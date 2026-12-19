using UnityEngine;

namespace ShooterMR
{
    // One component per tracked controller. No grab interaction is required.
    public sealed class GunController : MonoBehaviour
    {
        [SerializeField] private OVRInput.Controller controller = OVRInput.Controller.RTouch;
        [SerializeField] private Transform muzzle;
        [Tooltip("Use the same origin as the visible Meta controller pointer.")]
        [SerializeField] private Transform pointerOrigin;
        [SerializeField] private EndlessDirector director;
        [SerializeField] private LayerMask targetMask = 1 << 8;
        [SerializeField, Min(0.1f)] private float range = 30f;
        [SerializeField] private Vector3 aimRotationOffset;
        [SerializeField, Min(0f)] private float muzzleOffset = 0.08f;
        [SerializeField] private LineRenderer tracer;
        [SerializeField, Min(0.01f)] private float feedbackSeconds = 0.06f;
        private float _feedbackEnds;
        private bool _feedbackActive;

        public void Configure(OVRInput.Controller hand, Transform trackedAnchor, EndlessDirector game)
        {
            controller = hand;
            if (muzzle == null) muzzle = trackedAnchor;
            director = game;
            targetMask = LayerMask.GetMask("Target");
        }

        private void Update()
        {
            if (_feedbackActive && (Time.unscaledTime >= _feedbackEnds || director == null || !director.IsPlaying))
                StopFeedback();
            if (director == null || !director.IsPlaying || muzzle == null ||
                !OVRInput.GetControllerPositionTracked(controller) ||
                !OVRInput.GetControllerOrientationTracked(controller)) return;
            if (OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, controller)) Fire();
        }

        private void Fire()
        {
            director.RegisterShot();
            Vector3 direction = muzzle.rotation * Quaternion.Euler(aimRotationOffset) * Vector3.forward;
            Vector3 origin = muzzle.position + direction * muzzleOffset;
            if (pointerOrigin != null)
            {
                direction = pointerOrigin.forward;
                origin = pointerOrigin.position;
            }
            Vector3 end = origin + direction * range;
            bool targetHit = false;
            if (Physics.Raycast(origin, direction, out RaycastHit hit, range, targetMask,
                    QueryTriggerInteraction.Ignore))
            {
                end = hit.point;
                CreatureTarget creature = hit.collider.GetComponentInParent<CreatureTarget>();
                targetHit = creature != null && creature.Hit();
                if (creature == null) Debug.LogWarning($"[ShooterMR] Target collider {hit.collider.name} has no CreatureTarget.");
            }
            // Optional scene-authored tracer; haptics work without visual assets.
            if (tracer != null)
            {
                tracer.useWorldSpace = true;
                tracer.positionCount = 2;
                tracer.SetPosition(0, origin);
                tracer.SetPosition(1, end);
                tracer.startColor = tracer.endColor = targetHit ? Color.green : Color.cyan;
                tracer.enabled = true;
            }
            Debug.DrawLine(origin, end, targetHit ? Color.green : Color.cyan, feedbackSeconds);
            OVRInput.SetControllerVibration(0.7f, targetHit ? 0.6f : 0.2f, controller);
            _feedbackActive = true;
            _feedbackEnds = Time.unscaledTime + feedbackSeconds;
        }

        private void OnDisable() => StopFeedback();
        private void OnApplicationFocus(bool focused) { if (!focused) StopFeedback(); }
        private void StopFeedback()
        {
            if (_feedbackActive) OVRInput.SetControllerVibration(0f, 0f, controller);
            if (tracer != null) tracer.enabled = false;
            _feedbackActive = false;
        }
    }
}
