using UnityEngine;
using UnityEngine.Rendering;

namespace Howard.Interaction
{
    public class PickupTargetOutline : MonoBehaviour
    {
        [SerializeField] Material outlineMaterial;
        static readonly int MeshCenter = Shader.PropertyToID("_MeshCenter");
        MaterialPropertyBlock properties;

        // A draw lasts one frame and is restricted to the selecting player's camera.
        public void Draw(MeshRenderer[] renderers, Camera view) => Draw(renderers, view, outlineMaterial);

        public void Draw(MeshRenderer[] renderers, Camera view, Material material)
        {
            if (!isActiveAndEnabled || !material || !view || !view.isActiveAndEnabled) return;
            properties ??= new MaterialPropertyBlock();
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    renderer.forceRenderingOff || !renderer.TryGetComponent<MeshFilter>(out var filter)) continue;
                var mesh = filter.sharedMesh;
                if (!mesh) continue;
                properties.SetVector(MeshCenter, mesh.bounds.center);
                var settings = new RenderParams(material)
                {
                    camera = view,
                    layer = renderer.gameObject.layer,
                    matProps = properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false
                };
                for (int i = 0; i < mesh.subMeshCount; i++)
                    Graphics.RenderMesh(settings, mesh, i, renderer.localToWorldMatrix);
            }
        }
    }
}
