using System.Collections.Generic;
using Howard.Interaction;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Puzzles
{
    internal enum RitualStep { Read, NeedPaper, NeedPen, HoldMaterial, Create }

    public class EnemyPuzzle : NetworkBehaviour
    {
        public static EnemyPuzzle Active { get; private set; }
        public EnemyBrain hand, ear;
        public Howard.Progression.EscapeProgress escape;
        public PuzzleKind finishingKind = PuzzleKind.Finisher;
        public PuzzleStation book;
        public PuzzleItem paper, pen, practiceCircle;
        public NetworkObject circlePrefab;
        public bool includePracticeCircle = true;
        [Min(.1f)] public float craftingRange = 3;
        public PuzzleItem[] discs;
        [Min(1)] public int discCount = 5;
        public Color[] discColors;
        public bool debugLogging;
        public readonly NetworkVariable<bool> Knowledge = new();
        PuzzleItem lullaby, alternate;
        bool initialize;

        public override void OnNetworkSpawn()
        {
            Active = this;
            initialize = IsServer;
            for (int i = 0; i < discs.Length && i < discColors.Length; i++)
            {
                if (!discs[i]) continue;
                var renderer = discs[i].GetComponentInChildren<MeshRenderer>();
                var properties = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(properties);
                properties.SetColor("_BaseColor", discColors[i]);
                renderer.SetPropertyBlock(properties);
            }
        }

        void Update()
        {
            if (!initialize || !IsSpawned) return;
            initialize = false;
            var options = new List<PuzzleItem>();
            var ids = new HashSet<int>();
            foreach (var disc in discs)
            {
                if (!disc || options.Contains(disc) || !disc.GetComponent<PickupItem>().IsSpawned) continue;
                if (disc.kind == PuzzleKind.Disc && options.Count < Mathf.Max(1, discCount) && ids.Add(disc.discId))
                    options.Add(disc);
                else disc.GetComponent<NetworkObject>().Despawn(false);
            }
            if (options.Count > 0)
            {
                lullaby = options[Random.Range(0, options.Count)];
                alternate = options.Find(d => d != lullaby);
            }
            if (!includePracticeCircle && practiceCircle && practiceCircle.GetComponent<NetworkObject>().IsSpawned)
                practiceCircle.GetComponent<NetworkObject>().Despawn(false);
        }

        internal bool Alternate(PuzzleItem disc) => disc && disc == alternate;
        internal bool Correct(PuzzleItem disc) => disc && disc == lullaby;

        internal RitualStep NextStep(PickupInteractor player)
        {
            if (!Knowledge.Value) return RitualStep.Read;
            if (!Near(paper, PuzzleKind.Paper)) return RitualStep.NeedPaper;
            if (!Near(pen, PuzzleKind.Pen)) return RitualStep.NeedPen;
            if (!paper.GetComponent<PickupItem>().HeldBy(player) && !pen.GetComponent<PickupItem>().HeldBy(player))
                return RitualStep.HoldMaterial;
            return RitualStep.Create;
        }

        bool Near(PuzzleItem item, PuzzleKind required)
        {
            if (!item || item.kind != required) return false;
            var pickup = item.GetComponent<PickupItem>();
            return pickup.IsSpawned && (pickup.IsHeld || pickup.Available) &&
                Vector3.Distance(pickup.GameplayPosition, book.transform.position) <= craftingRange;
        }

        internal bool CanCraft(PickupInteractor player) =>
            player && player.IsSpawned && Vector3.Distance(player.transform.position,book.transform.position) <= craftingRange &&
            NextStep(player) == RitualStep.Create;

        internal bool Craft(PickupInteractor player)
        {
            if (!IsServer || !CanCraft(player)) return false;
            var output = book.slot;
            var point = output.position;
            var collider = circlePrefab.GetComponent<BoxCollider>();
            var halfSize = Vector3.Scale(collider.size, circlePrefab.transform.localScale) * .5f;
            // Try the authored slot first, then nearby clear positions around the book.
            if (Physics.CheckBox(point, halfSize, output.rotation, Physics.AllLayers, QueryTriggerInteraction.Ignore))
            {
                bool found = false;
                for (int i = 0; i < 8; i++)
                {
                    point = output.position + Quaternion.Euler(0, i * 45, 0) * Vector3.forward * .55f;
                    if (Physics.CheckBox(point, halfSize, output.rotation, Physics.AllLayers, QueryTriggerInteraction.Ignore)) continue;
                    found = true;
                    break;
                }
                if (!found) return false;
            }
            var circle = Instantiate(circlePrefab, point, output.rotation);
            circle.Spawn(true);
            if (debugLogging) Debug.Log($"[Server] Crafted {circle.name} #{circle.NetworkObjectId}, kind={circle.GetComponent<PuzzleItem>().kind} at {point}", circle);
            paper.GetComponent<NetworkObject>().Despawn(false);
            return true;
        }

        public override void OnNetworkDespawn()
        {
            if (Active == this) Active = null;
            initialize = false;
            lullaby = null;
        }
    }
}
