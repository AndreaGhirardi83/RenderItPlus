// Sun size, sun glow and the city's latitude/longitude for Render It! Plus (written from scratch).
//
// All four are fields of the game's DayNightProperties that its sky shader and sun path already use every
// frame, so changing them costs nothing. Sun size is a multiplier of the theme's value; the glow (the sun's
// corona, "anisotropy" of the sky's Mie scattering: closer to 1 = smaller, sharper corona) and the location
// either follow the theme/map or are overridden. The theme's values are recorded once per level, before
// the first change, and put back when an override is switched off or with the master switch OFF.
// Applied from ModManager.UpdateLighting (profile applies, master switch) and directly from the sliders.
using UnityEngine;

namespace RenderIt.Extras
{
    public static class SunAndPlace
    {
        static DayNightProperties _recordedFor;
        static float _size, _glow, _lat, _lon;                     // the theme's / map's values
        static float _wSize, _wGlow, _wLat, _wLon;                 // what we wrote last
        static bool _written;

        public static float ThemeSunGlow { get { Record(); return _recordedFor != null ? _glow : 0.9f; } }

        static void Record()
        {
            DayNightProperties dnp = DayNightProperties.instance;
            if (dnp == null || dnp == _recordedFor) return;
            _recordedFor = dnp;
            _written = false;
            _size = dnp.m_SunSize;
            _glow = dnp.m_SunAnisotropyFactor;
            _lat = dnp.m_Latitude;
            _lon = dnp.m_Longitude;
            Debug.Log("[Render It! Plus] Theme sun: size " + _size + ", glow " + _glow + ", latitude " + _lat + ", longitude " + _lon);
        }

        // A field that no longer holds what we wrote was changed by the game or another mod: that is the new base value.
        static void Adopt(float current, ref float theme, float written)
        {
            if (_written && current != written) theme = current;
        }

        public static void Apply()
        {
            DayNightProperties dnp = DayNightProperties.instance;
            if (dnp == null) return;
            Record();
            Adopt(dnp.m_SunSize, ref _size, _wSize);
            Adopt(dnp.m_SunAnisotropyFactor, ref _glow, _wGlow);
            Adopt(dnp.m_Latitude, ref _lat, _wLat);
            Adopt(dnp.m_Longitude, ref _lon, _wLon);

            ModConfig c = ModConfig.Instance;
            bool on = !MasterSwitch.Off;
            bool place = on && c.LocationOverride;
            _wSize = _size * (on ? Mathf.Clamp(c.SunSizeScale, 0.1f, 10f) : 1f);
            _wGlow = on && c.SunGlowOverride ? Mathf.Clamp(c.SunGlow, 0f, 0.995f) : _glow;
            _wLat = place ? Mathf.Clamp(c.Latitude, -80f, 80f) : _lat;
            _wLon = place ? Mathf.Clamp(c.Longitude, -180f, 180f) : _lon;
            // Write only what differs: a field we are not changing is left exactly as the game/theme has it.
            if (dnp.m_SunSize != _wSize) dnp.m_SunSize = _wSize;
            if (dnp.m_SunAnisotropyFactor != _wGlow) dnp.m_SunAnisotropyFactor = _wGlow;
            if (dnp.m_Latitude != _wLat) dnp.m_Latitude = _wLat;
            if (dnp.m_Longitude != _wLon) dnp.m_Longitude = _wLon;
            _written = true;
        }

        // Another mod (Theme Mixer, Play It!) wrote one of the four fields since the last Apply (OtherModsGuard)
        public static bool Overwritten()
        {
            DayNightProperties dnp = _recordedFor;
            return _written && dnp != null &&
                   (dnp.m_SunSize != _wSize || dnp.m_SunAnisotropyFactor != _wGlow || dnp.m_Latitude != _wLat || dnp.m_Longitude != _wLon);
        }

        // Level unloaded: put back the theme's values we changed (in case the object or its values survive the
        // reload, the next record must not take ours as the theme's), then forget.
        public static void Forget()
        {
            DayNightProperties dnp = _recordedFor;
            if (dnp != null && _written)
            {
                if (dnp.m_SunSize == _wSize) dnp.m_SunSize = _size;
                if (dnp.m_SunAnisotropyFactor == _wGlow) dnp.m_SunAnisotropyFactor = _glow;
                if (dnp.m_Latitude == _wLat) dnp.m_Latitude = _lat;
                if (dnp.m_Longitude == _wLon) dnp.m_Longitude = _lon;
            }
            _recordedFor = null;
            _written = false;
        }
    }
}
