using UnityEngine;
using UnityEngine.Rendering;

namespace Quest2DTo3D
{
    /// <summary>
    /// Scene-local reference container placed in BeachEnvironment.unity so the persistent
    /// BeachEnvironmentController in QuestCinema.unity can bind to all beach lighting,
    /// props, and materials when BeachEnvironment is loaded additively.
    /// </summary>
    public class BeachSceneBindings : MonoBehaviour
    {
        [Header("Beach Scene Objects")]
        public GameObject beachRoot;
        public Light sunLight;
        public ReflectionProbe skyboxReflectionProbe;
        public Volume postProcessVolume;
        public Light campfireLight;
        public Light[] lanternLights;
        public Renderer campfireEmberRenderer;
        public Renderer[] lanternCandleRenderers;

        [Header("Beach Dynamic Materials")]
        public Material oceanMaterial;
        public Material sandMaterial;
        public Material mountainMaterial;
        public Material[] foliageMaterials;
        public Material shipwreckMaterial;
    }
}
