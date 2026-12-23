// Fake Unity.RenderPipelines.Core.Runtime for the FeatherLab harness, with one part of the High Definition package.
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine.Rendering
{
    public class Volume : MonoBehaviour { public float weight; }
}

namespace UnityEngine.Rendering.HighDefinition
{
    public class HDAdditionalLightData : MonoBehaviour { }
}
