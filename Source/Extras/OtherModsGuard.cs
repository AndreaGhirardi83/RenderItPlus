// Keeps the values Render It! Plus sets when Theme Mixer, Play It!, Cubemap Replacer or Fog Controller write them too.
// Added only when one of them is enabled (Loading). Those mods write when they load or when their own panel is used, so a
// look every 16 frames is enough (a few float compares); a mod that writes all the time is followed on every frame.
// LateUpdate: after the other mods' Update, before the frame is drawn.
using UnityEngine;

namespace RenderIt.Extras
{
    public class OtherModsGuard : MonoBehaviour
    {
        private const int Interval = 16;
        private const int KeepWatching = 600;   // unchanged frames before going back to the slow pace

        private ModManager _manager;
        private int _frames, _inARow, _everyFrame;

        void Start()
        {
            _manager = GetComponent<ModManager>();
        }

        void LateUpdate()
        {
            if (_everyFrame > 0) _everyFrame--;
            else if (++_frames < Interval) return;
            _frames = 0;
            if (_manager == null || !_manager.RestoreOverwrittenValues()) { _inARow = 0; return; }
            if (++_inARow >= 3) _everyFrame = KeepWatching;
        }
    }
}
