// Game speed and day/night cycle speed.
// Logic derived from Play It! by keallu (https://github.com/keallu/CSL-PlayIt), MIT licence.
using System;
using ColossalFramework;
using RenderIt.Helpers;
using UnityEngine;

namespace RenderIt.Extras
{
    public class SpeedController : MonoBehaviour
    {
        private SimulationManager _simulation;
        private uint _previousFrameIndex;
        private uint _previousDayTimeOffset;
        private bool _timeScaleOwned;
        private float _dayFramesCarry;   // day/night cycle frame fractions not yet applied
        private bool _playItGameHeld, _playItDayHeld;   // Play It!'s component switched off here

        private static int _gameSpeedFreeFrame;

        // The game's speed is the one set here, or was until a moment ago: Play It! takes a few frames to put its own back.
        public static bool HoldsGameSpeed
        {
            get { return OwnGameSpeed || Time.frameCount < _gameSpeedFreeFrame; }
        }

        // Speed 1 = as in the game, or as another mod sets it
        private static bool OwnGameSpeed
        {
            get { return !Mathf.Approximately(Mathf.Clamp(ModConfig.Instance.GameSpeed, 0.01f, 3f), 1f); }
        }

        public void Start()
        {
            _simulation = Singleton<SimulationManager>.instance;
            // On game load: saved time of day (useful with the cycle stopped).
            if (ModConfig.Instance.DayTimeHour >= 0f) SetDayTimeHour(ModConfig.Instance.DayTimeHour);
            _previousFrameIndex = _simulation.m_currentFrameIndex;
            _previousDayTimeOffset = _simulation.m_dayTimeOffsetFrames;
        }

        // Moves the cycle to the given hour (0-24), like Play It!: only the time-of-day offset is changed.
        public static void SetDayTimeHour(float hour)
        {
            SimulationManager sim = Singleton<SimulationManager>.instance;
            hour = Mathf.Repeat(hour, 24f);
            uint target = (uint)(hour / 24f * SimulationManager.DAYTIME_FRAMES);
            sim.m_dayTimeOffsetFrames = (target - sim.m_currentFrameIndex) & (SimulationManager.DAYTIME_FRAMES - 1);
        }

        public void Update()
        {
            try
            {
                UpdateGameSpeed();
                UpdateDayNightSpeed();
            }
            catch (Exception e)
            {
                Debug.Log("[Render It! Plus] SpeedController:Update -> Exception: " + e.Message);
            }
        }

        public void OnDestroy()
        {
            if (_timeScaleOwned)
            {
                Time.timeScale = 1f;
            }
        }

        // Play It! sets its own speeds on every frame. For a speed set in Render It! Plus its component is switched off;
        // left at "as in the game" here, Play It! works as usual. Only when that changes.
        private static void HoldPlayIt(string objectName, string componentName, bool hold)
        {
            if (OtherMods.PlayIt == null) return;
            GameObject go = GameObject.Find(objectName);
            bool found = false;
            if (go != null)
            {
                foreach (MonoBehaviour component in go.GetComponents<MonoBehaviour>())
                {
                    if (component == null || component.GetType().Name != componentName) continue;
                    component.enabled = !hold;
                    found = true;
                }
            }
            if (!found) Debug.LogWarning("[Render It! Plus] Play It!: " + objectName + " not found, its speed may change the one set here");
        }

        private void UpdateGameSpeed()
        {
            float speed = Mathf.Clamp(ModConfig.Instance.GameSpeed, 0.01f, 3f);
            bool own = OwnGameSpeed;
            if (own != _playItGameHeld)
            {
                _playItGameHeld = own;
                HoldPlayIt("PlayItGameManager", "GameManager", own);
            }

            // At speed 1 Time.timeScale is left alone, so we don't fight other mods.
            if (!own)
            {
                if (_timeScaleOwned)
                {
                    Time.timeScale = 1f;
                    _timeScaleOwned = false;
                }
                return;
            }

            if (Time.timeScale != speed)
            {
                Time.timeScale = speed;
            }
            _timeScaleOwned = true;
            _gameSpeedFreeFrame = Time.frameCount + 10;
        }

        private void UpdateDayNightSpeed()
        {
            float speed = ModConfig.Instance.DayNightSpeed;
            bool paused = _simulation.SimulationPaused || _simulation.ForcedSimulationPaused;
            if ((speed != 0f) != _playItDayHeld)
            {
                _playItDayHeld = speed != 0f;
                HoldPlayIt("PlayItDayNightManager", "DayNightManager", _playItDayHeld);
            }

            if (speed == 0f)
            {
                // Game cycle: do nothing.
            }
            else if (speed < 0f)
            {
                // Time of day stopped: compensate for the simulation frames advancing.
                if (!paused && _simulation.m_dayTimeOffsetFrames == _previousDayTimeOffset)
                {
                    uint advanced = (uint)((int)_simulation.m_currentFrameIndex - (int)_previousFrameIndex);
                    _simulation.m_dayTimeOffsetFrames = _previousDayTimeOffset - advanced;
                }
            }
            else if (!paused)
            {
                // Speed 1..23: higher = faster day (same scale as Play It!).
                // Fractions are accumulated: in Play It! truncating every frame stalled the cycle at high FPS
                // or low speeds. Real time (not scaled by the game speed).
                _dayFramesCarry += Time.unscaledDeltaTime * speed * speed / 576f * SimulationManager.DAYTIME_FRAMES;
                uint offset = (uint)_dayFramesCarry;
                _dayFramesCarry -= offset;
                _simulation.m_dayTimeOffsetFrames = (_simulation.m_dayTimeOffsetFrames + offset) & (SimulationManager.DAYTIME_FRAMES - 1);
            }

            _previousFrameIndex = _simulation.m_currentFrameIndex;
            _previousDayTimeOffset = _simulation.m_dayTimeOffsetFrames;
        }
    }
}
