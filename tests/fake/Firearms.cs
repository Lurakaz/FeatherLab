// Fake shot queue of the game for the FeatherLab harness, part of the fake Assembly-CSharp. Compiled with Roslyn (with
// optimizations like the game's build) so that TryDequeue's IL has the shape of the game's: the age check compiles to
// "call ShotBacktrackData.get_Age, ldc.r8 0.2199999988079071, bge.un.s, ldc.i4.1, ret", the branch target starting with
// "ldarg.0, ldfld OnRequestTimedOut". Names, accessibility and members as in the game (checked against its metadata);
// the bodies follow the game's compiled TryDequeue.
using System;
using System.Collections.Generic;

namespace InventorySystem.Items.Firearms.Modules.Misc
{
    /// <summary>Harness: stands in for Mirror's NetworkTime.time.</summary>
    public static class FakeNetworkTime
    {
        public static double Time;
    }

    public readonly struct ShotBacktrackData
    {
        public readonly double CreationTimestamp;

        public ShotBacktrackData(double creationTimestamp)
        {
            CreationTimestamp = creationTimestamp;
        }

        public double Age
        {
            get { return FakeNetworkTime.Time - CreationTimestamp; }
        }

        public void ProcessShot(InventorySystem.Items.Firearms.Firearm firearm, Action<ReferenceHub> processingMethod) { }
    }

    public class FullAutoRateLimiter
    {
        protected int _cooldown;
    }

    public class FullAutoShotsQueue<T> : FullAutoRateLimiter
    {
        private const float NetworkShootRequestTimeout = 0.22f;

        public Action<T> OnRequestTimedOut;

        private readonly Queue<T> _queuedShots = new Queue<T>();
        private readonly Func<T, ShotBacktrackData> _dataSelector;

        public FullAutoShotsQueue(Func<T, ShotBacktrackData> dataSelector)
        {
            _dataSelector = dataSelector;
        }

        public bool Idle
        {
            get { return _queuedShots.Count == 0; }
        }

        public void Enqueue(T item)
        {
            _queuedShots.Enqueue(item);
        }

        public bool TryDequeue(ref T item)
        {
            while (true)
            {
                if (_cooldown > 0) return false;
                if (_queuedShots.Count == 0) return false;
                item = _queuedShots.Dequeue();
                ShotBacktrackData data = _dataSelector(item);
                if (data.Age < NetworkShootRequestTimeout) return true;
                OnRequestTimedOut?.Invoke(item);
            }
        }
    }
}

namespace InventorySystem.Items.Firearms.Modules
{
    using InventorySystem.Items.Firearms.Modules.Misc;

    public class AutomaticActionModule
    {
        private readonly struct ShotRequest
        {
            public readonly ShotBacktrackData Data;

            public ShotRequest(ShotBacktrackData data)
            {
                Data = data;
            }
        }

        private readonly FullAutoShotsQueue<ShotRequest> _serverQueuedRequests = new FullAutoShotsQueue<ShotRequest>(r => r.Data);
    }
}
