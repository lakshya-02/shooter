using System.Collections;
using UnityEngine;
using UnityEngine.AI;

namespace ShooterMR
{
    [RequireComponent(typeof(NavMeshAgent), typeof(SphereCollider))]
    public sealed class CreatureTarget : MonoBehaviour
    {
        [SerializeField] private NavMeshAgent agent;
        [SerializeField] private Transform visualRoot;
        [SerializeField] private ParticleSystem hitEffect;
        [SerializeField] private float lifetime = 8f;

        private EndlessDirector _director;
        private Vector3 _entryPoint;
        private Transform _head;
        private bool _resolved;

        public bool Initialize(EndlessDirector director, Vector3 entryPoint, Transform head)
        {
            _director = director;
            _entryPoint = entryPoint;
            _head = head;
            if (agent == null) agent = GetComponent<NavMeshAgent>();
            if (visualRoot == null) visualRoot = transform;
            if (director == null || head == null || agent == null || GetComponent<Collider>() == null)
                return false;
            // MRUK creates a custom agent type when it builds the room NavMesh.
            agent.enabled = false;
            agent.agentTypeID = director.AgentTypeId;
            agent.enabled = true;
            if (!agent.isOnNavMesh || !agent.Warp(entryPoint)) return false;
            agent.isStopped = false;
            StartCoroutine(Live());
            return true;
        }

        public bool Hit()
        {
            if (_resolved || _director == null || !_director.IsPlaying) return false;
            _resolved = true;
            StopAllCoroutines();
            if (agent != null && agent.isOnNavMesh) agent.isStopped = true;
            foreach (Collider collider in GetComponentsInChildren<Collider>()) collider.enabled = false;
            if (visualRoot != null && visualRoot != transform) visualRoot.gameObject.SetActive(false);
            hitEffect?.Play();
            _director.RegisterHit(this);
            Destroy(gameObject, hitEffect != null ? 0.35f : 0f);
            return true;
        }

        private IEnumerator Live()
        {
            Vector3 originalScale = visualRoot.localScale;
            visualRoot.localScale = Vector3.zero;
            for (float t = 0f; t < 0.25f; t += Time.deltaTime)
            {
                visualRoot.localScale = originalScale * Mathf.SmoothStep(0f, 1f, t / 0.25f);
                yield return null;
            }
            visualRoot.localScale = originalScale;

            float elapsed = 0f;
            float nextDestinationAttempt = 0f;
            while (!_resolved && elapsed < lifetime)
            {
                if (_director == null || !_director.IsPlaying || _head == null) yield break;
                if (Time.time >= nextDestinationAttempt && agent.isOnNavMesh && !agent.pathPending &&
                    (!agent.hasPath || agent.pathStatus != NavMeshPathStatus.PathComplete || agent.remainingDistance < 0.25f))
                {
                    nextDestinationAttempt = Time.time + 0.5f;
                    if (_director.TryGetSafeFloorPoint(transform.position, _head.position, out Vector3 destination))
                        agent.SetDestination(destination);
                }
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (_resolved) yield break;

            // ponytail: reuse the NavMesh for escape; authored portal traversal can replace this later.
            if (agent.isOnNavMesh) agent.SetDestination(_entryPoint);
            float deadline = Time.time + 3f;
            while (!_resolved && Time.time < deadline && agent.isOnNavMesh &&
                   (agent.pathPending || agent.remainingDistance > 0.25f))
                yield return null;

            if (_resolved) yield break;
            _resolved = true;
            _director.RegisterMiss(this);
            Destroy(gameObject);
        }
    }
}
