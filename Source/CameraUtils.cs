using UnityEngine;

namespace RenderIt
{
    // The city is rendered by the CameraController camera ("Main Camera").
    // With dynamic resolution (this mod's or another mod's) Camera.main may be a camera that only copies
    // the image to the screen.
    public static class CameraUtils
    {
        // How many rows of pixels the city camera renders in the width of one column: 1 = square pixels, 2 to 4 with dynamic
        // resolution's extra rows. What the effects size in pixels is counted in columns. The ambient occlusion has
        // its own copy (GTAOSettings.RowsPerColumn).
        public static int RowsPerColumn { get; private set; } = 1;

        public static void SetRowsPerColumn(int rows)
        {
            RowsPerColumn = rows;
            global::GTAO.GTAOSettings.RowsPerColumn = rows;
        }

        // The camera's height in square pixels
        public static int SquareHeight(Camera camera)
        {
            return camera.pixelHeight / RowsPerColumn;
        }

        public static Camera GetCityCamera()
        {
            CameraController cc = ToolsModifierControl.cameraController;
            if (cc == null) cc = Object.FindObjectOfType<CameraController>();
            if (cc != null)
            {
                Camera c = cc.GetComponent<Camera>();
                if (c != null) return c;
            }

            GameObject go = GameObject.Find("Main Camera");
            if (go != null)
            {
                Camera c = go.GetComponent<Camera>();
                if (c != null) return c;
            }

            // Never Camera.main: with dynamic resolution (this mod's or another's) it may only copy the image to the screen
            return null;
        }
    }
}
