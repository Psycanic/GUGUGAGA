using Unity.Netcode;

namespace Howard.Puzzles
{
    // NGO also sends this callback to late joiners for despawned scene objects.
    public class PuzzleVanish : NetworkBehaviour
    {
        public override void OnNetworkDespawn() => gameObject.SetActive(false);
    }
}
