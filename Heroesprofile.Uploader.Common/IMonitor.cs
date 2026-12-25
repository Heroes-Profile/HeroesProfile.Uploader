using System;
using System.Collections.Generic;

namespace Heroesprofile.Uploader.Common
{
    public interface IMonitor
    {
        event EventHandler<EventArgs<string>> ReplayAdded;

        /// <summary>Fires when replays may have been added without <see cref="ReplayAdded"/> firing for them.</summary>
        event EventHandler EventsLost;

        IEnumerable<string> ScanReplays();
        void Start();
        void Stop();
    }
}
