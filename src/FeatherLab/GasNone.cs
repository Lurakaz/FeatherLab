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

        /// <summary>Null: SCP:SL 15.0 has no setting for it.</summary>
        public Part? Tell(Settings s)
        {
            return null;
        }
    }
}
