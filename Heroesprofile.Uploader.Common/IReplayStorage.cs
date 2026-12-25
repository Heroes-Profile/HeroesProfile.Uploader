using System;
using System.Collections.Generic;
using System.Linq;

namespace Heroesprofile.Uploader.Common
{
    public interface IReplayStorage
    {
        /// <summary>Records a replay that has reached a final status.</summary>
        void Save(ReplayFile file);
        IEnumerable<ReplayFile> Load();
    }
}
