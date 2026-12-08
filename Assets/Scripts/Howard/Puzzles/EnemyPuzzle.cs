using System.Collections.Generic;
using Howard.Interaction;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Serialization;

namespace Howard.Puzzles
{
    internal enum RitualStep { Read, NeedPaper, NeedPen, HoldMaterial, Create }

    public enum CdAssignmentMode { WeightedRandom, FixedCounts }

    [System.Serializable]
    public class IncorrectTrack
    {
        public AudioClip clip;
        [Min(0)] public float weight = 1;
        [Min(0)] public int fixedCount;
        public string debugLabel;
    }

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
        public Color[] discColors;
        public bool debugLogging;

        [Header("Session CD tracks")]
        [SerializeField, InspectorName("Correct Lullaby Clip"), FormerlySerializedAs("correctLullabyTrack")]
        AudioClip correctLullabyClip;
        [SerializeField, InspectorName("CD Assignment Mode")] CdAssignmentMode cdAssignmentMode = CdAssignmentMode.FixedCounts;
        [SerializeField] List<IncorrectTrack> incorrectTracks = new();

        // Preserve older serialized scenes, including an open scene with unsaved changes.
        [SerializeField, HideInInspector, FormerlySerializedAs("cd1Track")] AudioClip legacyCd1;
        [SerializeField, HideInInspector, FormerlySerializedAs("cd2Track")] AudioClip legacyCd2;
        [SerializeField] bool debugDiscAudio;
        internal CdAssignmentMode AssignmentMode => cdAssignmentMode;
        internal IReadOnlyList<IncorrectTrack> IncorrectTracks => incorrectTracks;
        internal bool DebugDiscAudio => debugDiscAudio;
        public readonly NetworkVariable<bool> Knowledge = new();
        const int DiscCount = 5;
        bool initialize;

        // Each entry is indexed by the same serialized physical disc slot on every peer.
        internal const int LullabyId = 0;
        internal const int UnassignedId = -1;
        NetworkList<int> tracks;
        AudioClip[] sessionClips;

        void Awake() => tracks = new NetworkList<int>();

        void OnValidate() => MigrateLegacyTracks();

        void MigrateLegacyTracks()
        {
            if (!legacyCd1 && !legacyCd2) return;
            incorrectTracks ??= new List<IncorrectTrack>();
            if (incorrectTracks.Count == 0)
            {
                incorrectTracks.Add(new IncorrectTrack { clip = legacyCd1, weight = 50, fixedCount = 2 });
                incorrectTracks.Add(new IncorrectTrack { clip = legacyCd2, weight = 50, fixedCount = 2 });
            }
            legacyCd1 = legacyCd2 = null;
        }

        public override void OnNetworkSpawn()
        {
            Active = this;
            initialize = IsServer;
            MigrateLegacyTracks();
            var problem = ConfigurationError();
            if (problem != null)
                Debug.LogError($"CD puzzle configuration: {problem}", this);
            else
            {
                sessionClips = new AudioClip[incorrectTracks.Count + 1];
                sessionClips[LullabyId] = correctLullabyClip;
                for (int i = 0; i < incorrectTracks.Count; i++) sessionClips[i + 1] = incorrectTracks[i].clip;
                if (IsServer) DealTracks();
            }
            if (discs == null || discColors == null) return;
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
            if (!includePracticeCircle && practiceCircle && practiceCircle.GetComponent<NetworkObject>().IsSpawned)
                practiceCircle.GetComponent<NetworkObject>().Despawn(false);
        }

        string ConfigurationError()
        {
            var ids = new HashSet<int>();
            if (discs == null || discs.Length != DiscCount ||
                System.Array.Exists(discs, d => !d || !d.isActiveAndEnabled || d.kind != PuzzleKind.Disc || !ids.Add(d.discId)))
                return "Assign five active discs with distinct IDs.";
            if (!correctLullabyClip) return "Correct Lullaby Clip is missing.";
            if (incorrectTracks == null || incorrectTracks.Count == 0) return "Add at least one Incorrect Tracks entry.";
            long count = 0;
            double weight = 0;
            for (int i = 0; i < incorrectTracks.Count; i++)
            {
                var entry = incorrectTracks[i];
                if (entry == null || !entry.clip) return $"Incorrect Tracks entry {i + 1} is missing its AudioClip.";
                if (entry.clip == correctLullabyClip) return $"Remove the correct lullaby from Incorrect Tracks entry {i + 1}.";
                if (entry.weight < 0 || float.IsNaN(entry.weight) || float.IsInfinity(entry.weight) || entry.fixedCount < 0)
                    return $"Invalid weight or count for {entry.clip.name}. Use finite, nonnegative values.";
                count += entry.fixedCount;
                weight += entry.weight;
            }
            if (cdAssignmentMode == CdAssignmentMode.WeightedRandom && weight <= 0) return "At least one weight must be positive.";
            if (cdAssignmentMode == CdAssignmentMode.FixedCounts && count != DiscCount - 1)
                return $"Fixed Counts must total {DiscCount - 1}, currently {count}.";
            return null;
        }

        void DealTracks()
        {
            var deal = new int[DiscCount];
            deal[0] = LullabyId;
            if (cdAssignmentMode == CdAssignmentMode.FixedCounts)
            {
                int slot = 1;
                for (int i = 0; i < incorrectTracks.Count; i++)
                    for (int n = 0; n < incorrectTracks[i].fixedCount; n++) deal[slot++] = i + 1;
            }
            else
            {
                double totalWeight = 0;
                foreach (var entry in incorrectTracks) totalWeight += entry.weight;
                for (int i = 1; i < deal.Length; i++) deal[i] = DrawWeightedTrack(totalWeight);
            }
            for (int i = deal.Length - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                (deal[i], deal[j]) = (deal[j], deal[i]);
            }
            tracks.Clear();
            for (int i = 0; i < deal.Length; i++)
            {
                int track = deal[i];
                tracks.Add(track);
                if (debugDiscAudio)
                    Debug.Log($"[CD server] {cdAssignmentMode} disc={discs[i].discId} track={track} clip={sessionClips[track].name} " +
                        (track == LullabyId ? "lullaby" : incorrectTracks[track - 1].debugLabel), this);
            }
        }

        int DrawWeightedTrack(double totalWeight)
        {
            double ticket = Random.value * totalWeight;
            int lastPositive = UnassignedId;
            for (int i = 0; i < incorrectTracks.Count; i++)
            {
                float weight = incorrectTracks[i].weight;
                if (weight == 0) continue;
                lastPositive = i + 1;
                if (ticket < weight) return lastPositive;
                ticket -= weight;
            }
            return lastPositive; // Random.value can equal 1.
        }

        internal int TrackAt(int slot) => slot >= 0 && slot < tracks.Count ? tracks[slot] : UnassignedId;
        internal bool Correct(PuzzleItem disc) => TrackAt(System.Array.IndexOf(discs, disc)) == LullabyId;
        internal AudioClip ClipAt(int slot)
        {
            int id = TrackAt(slot);
            return sessionClips != null && id >= 0 && id < sessionClips.Length ? sessionClips[id] : null;
        }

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
            sessionClips = null;
            if (Active == this) Active = null;
            initialize = false;
        }
    }
}
