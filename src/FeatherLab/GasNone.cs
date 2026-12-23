namespace FeatherLab
{
    /// <summary>
    /// SCP:SL 15.0: the decontamination gas is left alone. Turning it off means switching the game's decontamination status
    /// and restoring the zone's locks (see Gas.cs, written for 14.2), and 15.0 rewrote that code. The gas also has not shown a
    /// measured cost yet.
    /// </summary>
    internal sealed class GasControl
    {
        public int OffCount = 0, BackOnCount = 0;

        public void Reset()
        {
        }

        public void Tick(Settings s, double now)
        {
        }

        public void Restore()
        {
        }

        public string Describe(Settings s)
        {
            return "left as the game runs it (decontamination_gas_off_after_seconds is not available for SCP:SL 15.0)";
        }
    }
}
