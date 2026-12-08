using System;
using System.Collections.Generic;
using Howard.Interaction;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Puzzles
{
    public enum StationKind { Book, Tester, Broadcast, Exit }
    public enum StationPhase { Empty, Loaded, Running, Wrong, Correct, Complete }

    public class PuzzleStation : NetworkBehaviour
    {
        static readonly HashSet<PuzzleStation> spawnedStations = new();
        public static IReadOnlyCollection<PuzzleStation> SpawnedStations => spawnedStations;
        public static event Action SpawnedStationsChanged;

        public StationKind kind;
        public Transform slot;
        [Min(0)] public float duration = 3;
        public bool enableTemporaryPuzzleFeedback = true;
        [InspectorName("Music Source")] public AudioSource speaker;
        public AudioSource insertionSource;
        public AudioClip insertionClip, ritualClip;

        readonly NetworkVariable<int> discSlot = new(-1);
        readonly NetworkVariable<double> playbackStart = new();
        double lastStart = double.NaN;
        float nextAudioAttempt;
        string lastIssue;
        bool playing;
        bool audioDeviceChanged;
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
                    var puzzle = EnemyPuzzle.Active;
                    int index = System.Array.IndexOf(puzzle.discs, disc);
                    if (!puzzle.ClipAt(index)) return;
                    discSlot.Value = index;
                    inserted = item;
                    item.Dock(slot);
                    phase.Value = StationPhase.Loaded;
                    InsertSoundRpc(index);
                    break;
                case StationPhase.Loaded:
                    if (!EnemyPuzzle.Active.ClipAt(discSlot.Value)) return;
                    playbackStart.Value = NetworkManager.ServerTime.Time;
                    finishAt = playbackStart.Value + duration;
                    phase.Value = StationPhase.Running;
                    break;
                case StationPhase.Correct:
                case StationPhase.Wrong:
                    if (!inserted || !inserted.Retrieve(player)) return;
                    inserted = null;
                    discSlot.Value = -1;
                    phase.Value = StationPhase.Empty;
                    break;
                default: return;
            }
            revision.Value++;
        }

#if HOWARD_PUZZLE_CHECKS
        internal int insertSounds, musicStarts;
        internal double PlaybackStartedAt => playbackStart.Value;
#endif
        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void InsertSoundRpc(int insertedSlot)
        {
            if (!insertionSource || !insertionClip) return;
            insertionSource.PlayOneShot(insertionClip);
            TracePlayback(insertionSource, insertionClip, "insert", 0, insertedSlot);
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

        public override void OnNetworkSpawn()
        {
            phase.OnValueChanged += OnPhase;
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            if (insertionClip && insertionClip.loadState == AudioDataLoadState.Unloaded)
                insertionClip.LoadAudioData();
            if (ritualClip && ritualClip.loadState == AudioDataLoadState.Unloaded) ritualClip.LoadAudioData();
            if (spawnedStations.Add(this))
                SpawnedStationsChanged?.Invoke();
        }
        public override void OnNetworkDespawn()
        {
            if (spawnedStations.Remove(this))
                SpawnedStationsChanged?.Invoke();
            phase.OnValueChanged -= OnPhase;
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            audioDeviceChanged = false;
            lastStart = double.NaN;
            lastIssue = null;
            nextAudioAttempt = 0;
            if (speaker) speaker.Stop();
            if (insertionSource) insertionSource.Stop();
            playing = false;
        }

        void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            // Even a source reporting isPlaying can have lost its DSP voice or seek position.
            audioDeviceChanged = true;
        }

        void LateUpdate()
        {
            if (!IsSpawned || !EnemyPuzzle.Active) return;
            bool active = crafting.Value || phase.Value == StationPhase.Running;
            if (!active)
            {
                if (playing && speaker) speaker.Stop();
                playing = false;
                lastStart = double.NaN;
                lastIssue = null;
                nextAudioAttempt = 0;
                audioDeviceChanged = false;
                return;
            }

            // The audio device can reset after spawn or halfway through a replicated run.
            // A remembered start time alone does not mean the local audio voice survived.
            bool sameRun = lastStart == playbackStart.Value;
            if (sameRun && playing && !audioDeviceChanged && speaker && speaker.isPlaying) return;
            if (AudioListener.pause || Time.unscaledTime < nextAudioAttempt) return;
            nextAudioAttempt = Time.unscaledTime + .1f;

            if (!speaker || !speaker.isActiveAndEnabled)
            {
                ReportIssue("missing or disabled playback source");
                return;
            }
            var clip = crafting.Value ? ritualClip : EnemyPuzzle.Active.ClipAt(discSlot.Value);
            if (!clip)
            {
                ReportIssue("waiting for the local clip or replicated track assignment");
                return;
            }
            if (clip.loadState == AudioDataLoadState.Unloaded)
            {
                if (!clip.LoadAudioData())
                {
                    ReportIssue($"could not load {clip.name}");
                    return;
                }
            }
            if (clip.loadState != AudioDataLoadState.Loaded)
            {
                ReportIssue($"{clip.name} audio data is {clip.loadState}");
                return;
            }

            double elapsed = System.Math.Max(0, NetworkManager.ServerTime.Time - playbackStart.Value);
            if (clip.samples <= 0 || clip.frequency <= 0) return;
            double sample = elapsed * clip.frequency * speaker.pitch;
            speaker.loop = !crafting.Value;
            if (!speaker.loop && sample >= clip.samples) return;
            speaker.clip = clip;
            speaker.timeSamples = Mathf.Clamp((int)(sample % clip.samples), 0, clip.samples - 1);
            speaker.Play();
            if (!speaker.isPlaying)
            {
                ReportIssue($"Play did not start {clip.name}");
                return;
            }
            lastIssue = null;
            audioDeviceChanged = false;
            playing = true;
            lastStart = playbackStart.Value;
#if HOWARD_PUZZLE_CHECKS
            if (!crafting.Value && !sameRun) musicStarts++;
#endif
            if (!crafting.Value) TracePlayback(speaker, clip, sameRun ? "resume" : "play", (float)elapsed, discSlot.Value);
        }

        void ReportIssue(string issue)
        {
            if (issue == lastIssue) return;
            lastIssue = issue;
            if (EnemyPuzzle.Active.DebugDiscAudio)
                Debug.LogWarning($"[CD {NetworkManager.LocalClientId}] {name} slot={discSlot.Value}: {issue}", this);
        }

        void TracePlayback(AudioSource source, AudioClip clip, string action, float offset, int slotIndex)
        {
            if (!EnemyPuzzle.Active || !EnemyPuzzle.Active.DebugDiscAudio) return;
            var listener = System.Array.Find(FindObjectsByType<AudioListener>(), l => l.isActiveAndEnabled);
            float distance = listener ? Vector3.Distance(source.transform.position, listener.transform.position) : -1;
            var group = source.outputAudioMixerGroup;
            float music = float.NaN, master = float.NaN;
            if (group)
            {
                group.audioMixer.GetFloat("Music", out music);
                group.audioMixer.GetFloat("Master", out master);
            }
            Debug.Log($"[CD {NetworkManager.LocalClientId}] {name} {action} slot={slotIndex} " +
                $"track={EnemyPuzzle.Active.TrackAt(slotIndex)} clip={clip.name} data={clip.loadState} " +
                $"offset={offset:F2}s playing={source.isPlaying} virtual={source.isVirtual} listener={listener} " +
                $"distance={distance:F1}m volume={source.volume} mute={source.mute} group={group} Music/Master={music}/{master} dB", this);
        }

        void OnPhase(StationPhase previous, StationPhase current)
        {
            if (current == StationPhase.Loaded && EnemyPuzzle.Active)
            {
                var clip = EnemyPuzzle.Active.ClipAt(discSlot.Value);
                if (clip && clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
            }
            // LateUpdate reads the complete replicated state before starting or stopping audio.
            if (EnemyPuzzle.Active && EnemyPuzzle.Active.DebugDiscAudio)
                Debug.Log($"[CD {NetworkManager.LocalClientId}] {name} {previous} -> {current}, slot={discSlot.Value}", this);
        }

        public string Prompt => phase.Value switch
        {
            StationPhase.Empty => "Insert CD",
            StationPhase.Loaded => kind == StationKind.Tester ? "Test CD" : "Broadcast CD",
            StationPhase.Running => kind == StationKind.Tester ? "Testing CD…" : "Broadcasting…",
            StationPhase.Correct when enableTemporaryPuzzleFeedback => "Lullaby Detected · Retrieve CD",
            StationPhase.Wrong when enableTemporaryPuzzleFeedback => kind == StationKind.Tester ?
                "Not a Lullaby · Retrieve CD" : "Incorrect CD · Retrieve CD",
            StationPhase.Correct or StationPhase.Wrong => kind == StationKind.Tester ?
                "Test Complete · Retrieve CD" : "Broadcast Ended · Retrieve CD",
            _ => "Broadcast Complete"
        };
    }
}
