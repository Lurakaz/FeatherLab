// Stub of the one Harmony 2 type FeatherLab compiles against: HarmonyLib.CodeInstruction with its public fields opcode, operand
// and labels (declared like this in Lib.Harmony 2.0 to 2.3 and in HarmonyX 2.x). Everything else of Harmony FeatherLab calls
// by reflection, so differences between Harmony versions cannot break it. Reference only, never shipped.
// Version 0.0.0.0: Mono then binds FeatherLab's reference to whichever 0Harmony the server has loaded, whatever its version.
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
[assembly: AssemblyVersion("0.0.0.0")]

namespace HarmonyLib
{
    public class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public List<Label> labels = new List<Label>();
    }
}
