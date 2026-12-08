using System;
using Howard.Audio;
using Howard.Interaction;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Howard.Progression
{
    public class EscapeProgress : NetworkBehaviour
    {
        public static EscapeProgress Active { get; private set; }
        public static event Action<EscapeProgress> ActiveChanged;
        public event Action StateChanged;

        [Min(1)] public int required = 2;
        [Min(0.1f)] public float hitCooldown = 1.5f;
        public BoxCollider zone;
        public Transform door;
        public CharacterAssigner assigner;
        public PickupInteractor parent, baby;
        public TMP_Text progressText, statusText;
        public string lockedMessage = "Collect all Mother's Fragments first.";
        public string unlockedMessage = "Exit unlocked. Reach the door together.";
        public WorldAudioEmitter exitAudio, itemSounds;
        readonly System.Collections.Generic.List<WorldAudioEmitter> itemVoices = new();
        public enum Cue : byte { Pickup, Throw, Impact, Collect }
        public void ItemCue(Cue cue, Vector3 point)
        {
            if (IsServer && Clip(cue)) PlayItemRpc(cue, point);
        }
        AudioClip Clip(Cue cue) => cue switch
        {
            Cue.Pickup => itemSounds.pickup, Cue.Throw => itemSounds.thrown,
            Cue.Impact => itemSounds.impact, _ => itemSounds.collect
        };
        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void PlayItemRpc(Cue cue, Vector3 point)
        {
            PlayAt(Clip(cue),point);
        }
        internal void PlayAt(AudioClip clip, Vector3 point, AudioSource settings = null, float volumeScale = 1f)
        {
            if (!clip) return;
            if (!settings) settings = itemSounds.GetComponent<AudioSource>();
            var free = itemVoices.Find(v => !v.GetComponent<AudioSource>().isPlaying);
            if (!free)
            {
                if (itemVoices.Count >= 8) return;
                free = Instantiate(itemSounds,itemSounds.transform.parent);
                itemVoices.Add(free);
            }
            free.transform.position = point;
            var source = free.GetComponent<AudioSource>();
            source.outputAudioMixerGroup = settings.outputAudioMixerGroup;
            source.volume = settings.volume;
            source.pitch = settings.pitch;
            source.spatialBlend = settings.spatialBlend;
            source.minDistance = settings.minDistance;
            source.maxDistance = settings.maxDistance;
            source.rolloffMode = settings.rolloffMode;
            if (source.rolloffMode == AudioRolloffMode.Custom)
                source.SetCustomCurve(AudioSourceCurveType.CustomRolloff,settings.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            source.PlayOneShot(clip, volumeScale);
#if HOWARD_PUZZLE_CHECKS
            Debug.Log($"Spatial cue {clip.name} at {point}");
#endif
        }
        public readonly NetworkVariable<int> Collected = new();
        public readonly NetworkVariable<bool> Complete = new();
        public readonly NetworkVariable<int> Lives = new(
            3, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        public readonly NetworkVariable<bool> Lost = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        readonly NetworkVariable<double> noticeUntil = new();
        public bool Unlocked => Collected.Value >= required;
        public bool Finished => Complete.Value || Lost.Value;
        Vector3 closed;
        double nextHitTime;
        bool returnRequested;

        void Awake() => closed = door.localPosition;
        internal void Collect(PickupItem item)
        {
            if (!IsServer || Finished || !item.Available) return;
            ItemCue(Cue.Collect,item.transform.position);
            item.NetworkObject.Despawn(true);
            Collected.Value++;
        }

        internal bool TryLoseLife()
        {
            if (!IsServer || !IsSpawned || Finished || Lives.Value <= 0)
                return false;

            double now = NetworkManager.ServerTime.Time;
            if (now < nextHitTime)
                return false;

            if (CanEscape())
            {
                Complete.Value = true;
                return false;
            }

            nextHitTime = now + hitCooldown;
            Lives.Value--;
            if (Lives.Value == 0)
                Lost.Value = true;
            return true;
        }

        internal void FinishForTesting(bool won)
        {
            if (!Debug.isDebugBuild || !IsServer || !IsSpawned || Finished)
                return;

            if (won) Complete.Value = true;
            else
            {
                Lives.Value = 0;
                Lost.Value = true;
            }
        }

        internal void InspectExit()
        {
            if (IsServer) noticeUntil.Value = NetworkManager.ServerTime.Time + 3;
        }

        public void RequestReturnToParty() => ReturnToPartyRpc();

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void ReturnToPartyRpc()
        {
            if (!IsServer || !IsSpawned || !Finished || returnRequested)
                return;

            var roles = PartyRoleCoordinator.Instance;
            if (roles == null || !roles.IsSpawned)
            {
                Debug.LogError("Cannot return to the party: PartyRoleCoordinator is not spawned.", this);
                return;
            }
            if (NetworkManager.SceneManager == null)
            {
                Debug.LogError("Cannot return to the party: NGO scene management is unavailable.", this);
                return;
            }

            roles.SetRolesLocked(false);
            returnRequested = true;
            var status = NetworkManager.SceneManager.LoadScene("Lobby", LoadSceneMode.Single);
            if (status == SceneEventProgressStatus.Started)
                return;

            returnRequested = false;
            roles.SetRolesLocked(true);
            Debug.LogError($"Could not return to Lobby: {status}.", this);
        }

        public override void OnNetworkSpawn()
        {
            Active = this;
            ActiveChanged?.Invoke(this);
            Collected.OnValueChanged += Changed;
            Lives.OnValueChanged += OnRunStateChanged;
            Complete.OnValueChanged += OnRunStateChanged;
            Lost.OnValueChanged += OnRunStateChanged;
            RefreshCount();
        }
        public override void OnNetworkDespawn()
        {
            Collected.OnValueChanged -= Changed;
            Lives.OnValueChanged -= OnRunStateChanged;
            Complete.OnValueChanged -= OnRunStateChanged;
            Lost.OnValueChanged -= OnRunStateChanged;
            if (Active == this)
            {
                Active = null;
                ActiveChanged?.Invoke(null);
            }
        }
        void OnRunStateChanged(int _, int __) => StateChanged?.Invoke();
        void OnRunStateChanged(bool _, bool __) => StateChanged?.Invoke();
        void Changed(int before,int after)
        {
            RefreshCount();
            if (before < required && Unlocked) exitAudio.Play(exitAudio.unlock);
        }
        void RefreshCount() => progressText.text = $"{Collected.Value}/{required} Fragments Collected";
        bool Inside(Transform player) => (zone.ClosestPoint(player.position) - player.position).sqrMagnitude < .000001f;
        bool CanEscape() => zone && assigner && parent && baby && Unlocked && assigner.HasAssignedPair() &&
                            NetworkManager.ConnectedClientsIds.Count == 2 &&
                            Inside(parent.transform) && Inside(baby.transform);

        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer && !Finished && CanEscape())
                Complete.Value = true;
            if (Unlocked) door.localPosition = Vector3.MoveTowards(door.localPosition,closed+Vector3.up*3,Time.deltaTime*2);
            statusText.text = Unlocked ? unlockedMessage : NetworkManager.ServerTime.Time < noticeUntil.Value ? lockedMessage : "";
        }
    }
}
