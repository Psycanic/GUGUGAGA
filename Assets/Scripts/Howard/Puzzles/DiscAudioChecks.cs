#if HOWARD_PUZZLE_CHECKS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Howard.Interaction;
using Howard.Progression;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

namespace Howard.Puzzles
{
    // Only included in the two-player regression build. Sample the listener after the mixer.
    internal static class DiscAudioChecks
    {
        internal static IEnumerator Run(EnemyPuzzle director, PickupInteractor local)
        {
            var stations = Object.FindObjectsByType<PuzzleStation>();
            var tester = stations.Single(s => s.kind == StationKind.Tester);
            var broadcast = stations.Single(s => s.kind == StationKind.Broadcast);
            var parent = director.escape.parent;
            var listener = Object.FindObjectsByType<AudioListener>().Single(l => l.isActiveAndEnabled);
            yield return new WaitUntil(() => director.ClipAt(4));
            var slots = Enumerable.Range(0, 5).ToArray();
            var deal = slots.Select(director.TrackAt).ToArray();
            Require(deal.Count(t => t == EnemyPuzzle.LullabyId) == 1 && slots.All(i => director.ClipAt(i)),
                "exactly one lullaby and five mapped clips");
            for (int i = 0; i < director.IncorrectTracks.Count; i++)
            {
                var entry = director.IncorrectTracks[i];
                int occurrences = deal.Count(id => id == i + 1);
                if (director.AssignmentMode == CdAssignmentMode.FixedCounts)
                    Require(occurrences == entry.fixedCount, $"fixed count for {entry.clip.name}");
                else if (entry.weight == 0) Require(occurrences == 0, $"zero weight excludes {entry.clip.name}");
            }
            Debug.Log("CD deal " + director.AssignmentMode + " " + string.Join(",", slots.Select(i =>
                $"{director.discs[i].discId}={deal[i]}:{director.ClipAt(i).name}")));
            foreach (var station in new[] { tester, broadcast })
            {
                foreach (var source in new[] { station.speaker, station.insertionSource })
                {
                    var group = source.outputAudioMixerGroup;
                    var bus = source == station.speaker ? "Music" : "SFX";
                    Require(source.isActiveAndEnabled && !source.mute && source.volume > 0 &&
                        source.spatialBlend == 1 && group && group.name == bus &&
                        group.audioMixer.GetFloat(bus, out float gain) && gain > -10 &&
                        group.audioMixer.GetFloat("Master", out float master) && master > -10, "live " + bus + " route");
                }
            }
            if (parent.IsOwner)
            {
                parent.GetComponent<CharacterMovement>().enabled = false;
                parent.GetComponent<CharacterController>().enabled = false;
                parent.GetComponent<CharacterLook>().enabled = false;
            }
            yield return Approach(parent, tester);
            float distance = Vector3.Distance(listener.transform.position, tester.transform.position);
            Require(distance < 3 && !AudioListener.pause && AudioListener.volume > 0, "local listener in interaction range");
            Debug.Log($"CD listener={local.name} distance={distance:F2}m sampleRate={AudioSettings.outputSampleRate}");
            if (parent.IsOwner)
            {
                yield return new WaitUntil(() => parent.Station == tester);
                yield return Press(Key.E);
            }
            yield return new WaitForSeconds(.35f);
            Require(tester.insertSounds == 0 && tester.Prompt == "Insert CD", "empty-handed E is silent");

            var stationUses = new Dictionary<PuzzleStation, int> { [tester] = 0, [broadcast] = 0 };
            int count = 0;
            foreach (int index in slots.OrderBy(i => deal[i] == EnemyPuzzle.LullabyId))
            {
                count++;
                var disc = director.discs[index].GetComponent<PickupItem>();
                yield return Approach(parent, tester);
                var point = parent.transform.position + Vector3.forward * .9f;
                point.y = .08f;
                if (director.IsServer) Park(disc, point);
                if (parent.IsOwner)
                {
                    yield return new WaitUntil(() => Vector3.Distance(disc.transform.position, point) < .15f);
                    Aim(parent, disc.transform.position);
                    yield return new WaitUntil(() => parent.LocalTarget == disc);
                    yield return Press(Key.F);
                }
                yield return new WaitUntil(() => disc.HeldBy(parent));
                foreach (var station in count == 1 ? new[] { tester, tester, broadcast } : new[] { tester, broadcast })
                {
                    int use = ++stationUses[station];
                    yield return Approach(parent, station);
                    if (parent.IsOwner)
                    {
                        yield return new WaitUntil(() => parent.Station == station);
                        Require(Object.FindObjectsByType<TMPro.TMP_Text>().Any(t => t.text == "[E] Use"),
                            "visible station E prompt");
                        yield return Press(Key.E);
                    }
                    yield return new WaitUntil(() => station.insertSounds == use);
                    Require(!station.speaker.isPlaying, "insertion and playback are separate actions");
                    yield return MeasureIsolated(station.insertionSource, station.name + " insertion " + use, .45f);
                    if (station == tester && use == 2)
                    {
                        Require(director.ClipAt(index).UnloadAudioData(), "simulate track unloading after insertion");
                    }
                    if (parent.IsOwner)
                    {
                        yield return new WaitForSeconds(.25f);
                        yield return Press(Key.E);
                    }
                    yield return new WaitUntil(() => station.musicStarts == use);
                    Require(station.speaker.clip == director.ClipAt(index) && station.speaker.isPlaying,
                        station.name + " plays shared track");
                    Debug.Log($"CD play {station.name} disc={director.discs[index].discId} clip={station.speaker.clip.name} offset={station.speaker.time:F3}");
                    if (station == tester && count == slots.Length)
                    {
                        yield return new WaitForSeconds(.2f);
                        Require(AudioSettings.Reset(AudioSettings.GetConfiguration()), "audio configuration reset");
                        // A device reset can take multiple DSP buffers. Require both a moving
                        // sample cursor and agreement with the server clock before checking signal.
                        double deadline = Time.realtimeSinceStartupAsDouble + 1.35;
                        int previousSample = station.speaker.timeSamples;
                        bool synchronized = false;
                        double elapsed = 0;
                        do
                        {
                            yield return null;
                            elapsed = station.NetworkManager.ServerTime.Time - station.PlaybackStartedAt;
                            int sample = station.speaker.timeSamples;
                            synchronized = station.speaker.isPlaying && sample > previousSample &&
                                elapsed > .25 && Math.Abs((double)sample / station.speaker.clip.frequency - elapsed) < .30;
                            previousSample = sample;
                        } while (!synchronized && Time.realtimeSinceStartupAsDouble < deadline);
                        Debug.Log($"CD reset clock {station.name}: local={station.speaker.time:F3} server={elapsed:F3}");
                        Require(synchronized, "resume at server offset after reset");
                    }
                    yield return MeasureTrack(station, director.ClipAt(index), listener);
                    bool final = station == broadcast && deal[index] == EnemyPuzzle.LullabyId;
                    yield return new WaitUntil(() => final ? station.Prompt == "Broadcast Complete" : station.Prompt.Contains("Retrieve"));
                    yield return null; // The local speaker reconciles the phase in LateUpdate.
                    Require(!station.speaker.isPlaying && station.insertSounds == use && station.musicStarts == use,
                        "one cue, one playback, clean stop");
                    Require(!station.Prompt.Contains("Lullaby") && !station.Prompt.Contains("Incorrect"), "neutral player feedback");
                    if (station == broadcast)
                        Require(director.ear.IsSpawned && director.ear.GetComponent<EnemySequence>().Phase ==
                            (final ? EnemyPhase.Sleeping : EnemyPhase.Alive), "broadcast outcome");
                    if (final) continue;
                    // Give both peers time to observe the finished phase before retrieving.
                    if (parent.IsOwner)
                    {
                        yield return new WaitForSeconds(.4f);
                        yield return Press(Key.E);
                    }
                    yield return new WaitUntil(() => disc.HeldBy(parent));
                    Require(director.TrackAt(index) == deal[index], "retrieval preserves assignment");
                }
                if (count < slots.Length)
                {
                    yield return new WaitForSeconds(.5f);
                    if (director.IsServer)
                    {
                        disc.Release(Vector3.zero, 0);
                        parent.Forget(disc);
                        Park(disc, new Vector3(-8 - index, .1f, -7));
                    }
                    yield return new WaitUntil(() => !disc.IsHeld);
                }
            }
            Require(deal.SequenceEqual(slots.Select(director.TrackAt)), "session mapping remains fixed");
        }

        static void Park(PickupItem item, Vector3 position)
        {
            var body = item.GetComponent<Rigidbody>();
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.position = position;
            item.GetComponent<NetworkTransform>().Teleport(position, Quaternion.identity, item.transform.localScale);
        }

        static IEnumerator Approach(PickupInteractor parent, PuzzleStation station)
        {
            var origin = station.transform.position + Vector3.back * 1.55f;
            origin.y = 1;
            if (parent.IsOwner)
            {
                parent.transform.SetPositionAndRotation(origin, Quaternion.identity);
                parent.GetComponent<NetworkTransform>().Teleport(origin, Quaternion.identity, parent.transform.localScale);
                Aim(parent, station.slot.position);
            }
            yield return new WaitUntil(() => Vector3.Distance(parent.transform.position, origin) < .1f);
            yield return new WaitForSeconds(.45f);
        }

        static void Aim(PickupInteractor actor, Vector3 target)
        {
            actor.ViewCamera.transform.parent.rotation = Quaternion.LookRotation(target - actor.ViewCamera.transform.position);
            Physics.SyncTransforms();
        }

        static IEnumerator Press(Key key)
        {
            var keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
        }

        static IEnumerator MeasureTrack(PuzzleStation station, AudioClip expected, AudioListener listener)
        {
            var source = station.speaker;
            var mixer = source.outputAudioMixerGroup.audioMixer;
            Require(mixer.GetFloat("Music", out float music) && music > -10 &&
                mixer.GetFloat("Master", out float master) && master > -10, "audible Music and Master");
            Require(listener.isActiveAndEnabled && !AudioListener.pause && AudioListener.volume > 0 &&
                Vector3.Distance(listener.transform.position, source.transform.position) < 3, "listener at station");
            var samples = new float[1024];
            float peak = 0;
            int start = source.timeSamples;
            double end = Time.realtimeSinceStartupAsDouble + .45;
            while (Time.realtimeSinceStartupAsDouble < end)
            {
                Require(source.isActiveAndEnabled && source.isPlaying && !source.isVirtual && source.clip == expected,
                    "CD source stays active in the gameplay mix");
                source.GetOutputData(samples, 0);
                foreach (float sample in samples) peak = Mathf.Max(peak, Mathf.Abs(sample));
                yield return null;
            }
            Require(peak > .002f && source.timeSamples != start, "CD waveform and playback clock advance");
            Debug.Log($"CD source {station.name} {expected.name}: peak={peak:F6} samples={start}->{source.timeSamples}");

            yield return MeasureIsolated(source, station.name + " " + expected.name, .55f);
        }

        static IEnumerator MeasureIsolated(AudioSource source, string label, float seconds)
        {
            // Attribute the listener signal to this source, even in a scene with loud ambience.
            var others = Object.FindObjectsByType<AudioSource>().Where(s => s != source && !s.mute).ToArray();
            foreach (var other in others) other.mute = true;
            try
            {
                yield return new WaitForSeconds(.12f); // Drain other voices from the output buffer.
                yield return Measure(label, seconds);
            }
            finally
            {
                foreach (var other in others) if (other) other.mute = false;
            }
        }

        static IEnumerator Measure(string label, float seconds)
        {
            var samples = new float[1024];
            float peak = 0;
            double end = Time.realtimeSinceStartupAsDouble + seconds;
            while (Time.realtimeSinceStartupAsDouble < end)
            {
                for (int ch = 0; ch < 2; ch++)
                {
                    AudioListener.GetOutputData(samples, ch);
                    foreach (float sample in samples) peak = Mathf.Max(peak, Mathf.Abs(sample));
                }
                yield return null;
            }
            Debug.Log($"CD output {label}: peak={peak:F6}");
            Require(peak > .002f, label + " listener signal");
        }

        static void Require(bool value, string description)
        {
            if (value) return;
            Debug.LogError("CD FAILED: " + description);
            Application.Quit(3);
            throw new InvalidOperationException(description);
        }
    }
}
#endif
