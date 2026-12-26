using ColossalFramework.UI;
using UnityEngine;

namespace RenderIt
{
    // Profile hotkeys (Advanced tab). The returned number is the index in ModInvariables.KeymappingNames and is what
    // ModConfig stores: 1-35 = LEFT CTRL + key, 36-70 = LEFT ALT + key, in the order of Keys below. 0 = none.
    public static class KeyChecker
    {
        private static readonly KeyCode[] Keys =
        {
            KeyCode.A, KeyCode.B, KeyCode.C, KeyCode.D, KeyCode.E, KeyCode.F, KeyCode.G, KeyCode.H, KeyCode.I,
            KeyCode.J, KeyCode.K, KeyCode.L, KeyCode.M, KeyCode.N, KeyCode.O, KeyCode.P, KeyCode.Q, KeyCode.R,
            KeyCode.S, KeyCode.T, KeyCode.U, KeyCode.V, KeyCode.W, KeyCode.X, KeyCode.Y, KeyCode.Z,
            KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4, KeyCode.Alpha5, KeyCode.Alpha6,
            KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9
        };

        public static bool GetKeyCombo(out int key)
        {
            key = 0;

            // Left Ctrl wins over Left Alt when both are held, and the first key of the table when several go down
            // in the same frame.
            bool ctrl = Input.GetKey(KeyCode.LeftControl);
            if (!ctrl && !Input.GetKey(KeyCode.LeftAlt))
            {
                return false;
            }

            // Not while typing (Ctrl+C, Ctrl+V), nor for the shortcuts with Shift (Alt+Shift+R = everything off, Alt+Shift+Z = GTAO)
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || UIView.activeComponent is UITextField)
            {
                return false;
            }

            for (int i = 0; i < Keys.Length; i++)
            {
                if (Input.GetKeyDown(Keys[i]))
                {
                    key = ctrl ? i + 1 : i + 1 + Keys.Length;
                    return true;
                }
            }

            return false;
        }
    }
}
