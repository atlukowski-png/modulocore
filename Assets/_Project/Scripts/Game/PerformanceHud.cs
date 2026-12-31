using UnityEngine;

namespace Reclaim.Game
{
    /// <summary>
    /// Small always-visible frame-rate readout for comparing streaming and view-distance changes.
    /// Reports the average FPS over the most recent half-second window.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PerformanceHud : MonoBehaviour
    {
        private const float UpdateInterval = 0.5f;
        private float _elapsed;
        private int _frames;
        private int _fps;
        private GUIStyle _style;
        private string _label = "FPS --";

        private void Update()
        {
            _frames++;
            _elapsed += Time.unscaledDeltaTime;
            if (_elapsed < UpdateInterval)
                return;

            _fps = Mathf.RoundToInt(_frames / Mathf.Max(_elapsed, 0.0001f));
            _label = "FPS " + _fps;
            _frames = 0;
            _elapsed = 0f;
        }

        private void OnGUI()
        {
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 18,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                _style.normal.textColor = Color.white;
            }

            Rect background = new Rect(Screen.width - 104f, 10f, 94f, 30f);
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.58f);
            GUI.DrawTexture(background, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(background, _label, _style);
            GUI.color = previous;
        }
    }
}
