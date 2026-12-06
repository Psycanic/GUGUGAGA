using Howard.Interaction;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Puzzles
{
    public enum StationKind { Book, Tester, Broadcast, Exit }
    public enum StationPhase { Empty, Loaded, Running, Wrong, Correct, Complete }

    public class PuzzleStation : NetworkBehaviour
    {
        public StationKind kind;
        public Transform slot;
        [Min(0)] public float duration = 3;
        public bool enableTemporaryPuzzleFeedback = true;
        public AudioSource speaker, insertionSource;
        public AudioClip insertionClip, alternateTrack;
        readonly NetworkVariable<bool> useAlternate = new();
        public AudioClip correctClip, incorrectClip, ritualClip, lullabyClip;
        readonly NetworkVariable<int> playingDisc = new();
        readonly NetworkVariable<double> playbackStart = new();
        readonly NetworkVariable<bool> useLullabyClip = new();
        double lastStart = double.NaN;
        bool playing;
        public MeshRenderer[] renderers;
        readonly NetworkVariable<StationPhase> phase = new();
        readonly NetworkVariable<int> revision = new();
        public int Revision => revision.Value;
        PickupItem inserted;
        double finishAt;
        PickupInteractor crafter;
        readonly NetworkVariable<bool> crafting = new();
        readonly NetworkVariable<double> knowledgeNoticeUntil = new();
        public string Label(PickupInteractor player)
        {
            if (kind == StationKind.Exit) return EnemyPuzzle.Active.escape.Unlocked ? "Escape together" : EnemyPuzzle.Active.escape.lockedMessage;
            if (kind != StationKind.Book) return Prompt;
            if (crafting.Value) return "Creating Magic Circle…";
            if (enableTemporaryPuzzleFeedback && NetworkManager.ServerTime.Time < knowledgeNoticeUntil.Value)
                return "Ritual Knowledge Unlocked";
            if (!EnemyPuzzle.Active) return "";
            return EnemyPuzzle.Active.NextStep(player) switch
            {
                RitualStep.Read => "Read Ritual Book",
                RitualStep.NeedPaper => "Paper Required",
                RitualStep.NeedPen => "Pen Required",
                RitualStep.HoldMaterial => "Hold Paper or Pen",
                _ => "Create Magic Circle"
            };
        }

        internal void Use(PickupInteractor player)
        {
            if (!IsServer || !IsSpawned || !EnemyPuzzle.Active) return;
            if (kind == StationKind.Exit) { EnemyPuzzle.Active.escape.InspectExit(); return; }
            if (kind == StationKind.Book)
            {
                var director = EnemyPuzzle.Active;
                if (this != director.book || crafting.Value) return;
                if (!director.Knowledge.Value)
                {
                    director.Knowledge.Value = true;
                    knowledgeNoticeUntil.Value = NetworkManager.ServerTime.Time + 1;
                }
                else if (director.CanCraft(player))
                {
                    crafter = player;
                    crafting.Value = true;
                    playbackStart.Value = NetworkManager.ServerTime.Time;
                    finishAt = playbackStart.Value + duration;
                }
                else return;
                revision.Value++;
                return;
            }
            switch (phase.Value)
            {
                case StationPhase.Empty:
                    var item = player.Held;
                    if (!item || !item.TryGetComponent<PuzzleItem>(out var disc) || disc.kind != PuzzleKind.Disc) return;
                    playingDisc.Value = disc.discId;
                    useLullabyClip.Value = EnemyPuzzle.Active.Correct(disc);
                    useAlternate.Value = EnemyPuzzle.Active.Alternate(disc);
                    inserted = item;
                    item.Dock(slot);
                    phase.Value = StationPhase.Loaded;
                    InsertSoundRpc();
                    break;
                case StationPhase.Loaded:
                    playbackStart.Value = NetworkManager.ServerTime.Time;
                    finishAt = playbackStart.Value + duration;
                    phase.Value = StationPhase.Running;
                    break;
                case StationPhase.Correct:
                case StationPhase.Wrong:
                    if (!inserted || !inserted.Retrieve(player)) return;
                    inserted = null;
                    phase.Value = StationPhase.Empty;
                    break;
                default: return;
            }
            revision.Value++;
        }

#if HOWARD_PUZZLE_CHECKS
        internal int insertSounds;
#endif
        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void InsertSoundRpc()
        {
            if (!insertionSource || !insertionClip) return;
            insertionSource.PlayOneShot(insertionClip);
#if HOWARD_PUZZLE_CHECKS
            if (insertionClip.name == "cdPutIn" && insertionSource.spatialBlend == 1 &&
                insertionSource.outputAudioMixerGroup.name == "SFX") insertSounds++;
#endif
        }

        void Update()
        {
            if (!IsSpawned || !IsServer) return;
            if (crafting.Value && (!crafter || !EnemyPuzzle.Active || !EnemyPuzzle.Active.CanCraft(crafter)))
            {
                crafter = null;
                crafting.Value = false;
                revision.Value++;
            }
            if (crafting.Value && NetworkManager.ServerTime.Time >= finishAt)
            {
                if (EnemyPuzzle.Active) EnemyPuzzle.Active.Craft(crafter);
                crafter = null;
                crafting.Value = false;
                revision.Value++;
            }
            if (phase.Value != StationPhase.Running || NetworkManager.ServerTime.Time < finishAt) return;
            var director = EnemyPuzzle.Active;
            if (!director || !inserted) return;
            bool correct = director.Correct(inserted.GetComponent<PuzzleItem>());
            if (correct && kind == StationKind.Broadcast)
            {
                director.ear.GetComponent<Howard.Progression.EnemySequence>().Transition(Howard.Progression.EnemyPhase.Alive, Howard.Progression.EnemyPhase.Sleeping);
                phase.Value = StationPhase.Complete;
            }
            else phase.Value = correct ? StationPhase.Correct : StationPhase.Wrong;
            revision.Value++;
        }

        public override void OnNetworkSpawn() => phase.OnValueChanged += OnPhase;
        public override void OnNetworkDespawn()
        {
            phase.OnValueChanged -= OnPhase;
            if (speaker) speaker.Stop();
            playing = false;
        }

        void LateUpdate()
        {
            if (!IsSpawned || !speaker || !EnemyPuzzle.Active) return;
            bool active = crafting.Value || phase.Value == StationPhase.Running;
            if (!active)
            {
                if (playing) speaker.Stop();
                playing = false;
                return;
            }
            if (playing && lastStart == playbackStart.Value) return;
            playing = true;
            lastStart = playbackStart.Value;
            AudioClip clip = ritualClip;
            if (!crafting.Value)
            {
                var disc = System.Array.Find(EnemyPuzzle.Active.discs, d => d && d.discId == playingDisc.Value);
                clip = useLullabyClip.Value && lullabyClip ? lullabyClip : useAlternate.Value && alternateTrack ? alternateTrack : disc ? disc.music : null;
            }
            if (!clip) return;
            float offset = (float)(NetworkManager.ServerTime.Time-lastStart) * speaker.pitch;
            if (offset >= clip.length) return;
            speaker.clip = clip;
            speaker.time = Mathf.Max(0,offset);
            speaker.Play();
        }
        void OnPhase(StationPhase previous, StationPhase current)
        {
            if (!speaker) return;
            speaker.Stop();
            playing = false;
            var clip = current == StationPhase.Correct || current == StationPhase.Complete ? correctClip :
                current == StationPhase.Wrong ? incorrectClip : null;
            if (clip) speaker.PlayOneShot(clip);
        }

        public string Prompt => phase.Value switch
        {
            StationPhase.Empty => "Insert CD",
            StationPhase.Loaded => kind == StationKind.Tester ? "Test CD" : "Broadcast CD",
            StationPhase.Running => kind == StationKind.Tester ? "Testing CD…" : "Broadcasting…",
            StationPhase.Correct => enableTemporaryPuzzleFeedback ? "Lullaby Detected · Retrieve CD" : "Retrieve CD",
            StationPhase.Wrong => enableTemporaryPuzzleFeedback ? (kind == StationKind.Tester ? "Not a Lullaby · Retrieve CD" : "Incorrect CD · Retrieve CD") : "Retrieve CD",
            _ => "Broadcast Complete"
        };
    }
}
