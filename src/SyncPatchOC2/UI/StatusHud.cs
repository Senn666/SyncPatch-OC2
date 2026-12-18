using System;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Patch;
using UnityEngine;

namespace SyncPatchOC2.UI
{
    /// <summary>
    /// U1-U5 状态徽标（IMGUI）：左下角小字，SyncPatch 白色前缀 + 状态词分色。
    /// 三态：未启用（黄，补丁关）/ 未生效（红，已启用但未就绪/收敛，含熔断）/ 生效中（绿）。
    /// 始终显示；AlwaysShow=false 时状态变化后显示数秒再隐藏。
    /// 只读，不改游戏行为；字号/透明度/偏移/显示模式全部配置化。
    /// </summary>
    internal sealed class StatusHud
    {
        private const string Prefix = "SyncPatch";
        private const string TextDisabled = "未启用";
        private const string TextInactive = "未生效";
        private const string TextActive = "生效中";

        private const string ColorPrefix = "<color=#FFFFFF>";
        private const string ColorYellow = "<color=#FFD54A>";
        private const string ColorRed = "<color=#FF5252>";
        private const string ColorGreen = "<color=#69F0AE>";
        private const string ColorEnd = "</color>";

        private readonly PluginConfig _config;
        private readonly LogRouter _log;
        private GUIStyle _style;
        private int _styleFontSize = -1;
        private string _lastMarkup;
        private float _visibleUntil;
        private float _lastNow;

        public StatusHud(PluginConfig config, LogRouter log)
        {
            _config = config;
            _log = log;
        }

        /// <summary>每帧调用：更新状态文本与显隐计时（非长显模式）。</summary>
        public void Tick(float now)
        {
            _lastNow = now;
            string markup = BuildMarkup();
            if (markup != _lastMarkup)
            {
                _lastMarkup = markup;
                _visibleUntil = now + Mathf.Max(0.5f, _config.HudChangeVisibleSeconds.Value);
            }
        }

        /// <summary>BepInEx BaseUnityPlugin.OnGUI 中调用。</summary>
        public void OnGUI()
        {
            try
            {
                if (string.IsNullOrEmpty(_lastMarkup))
                {
                    return;
                }
                if (!_config.HudAlwaysShow.Value && _lastNow > _visibleUntil)
                {
                    return;
                }
                EnsureStyle();

                float alpha = Mathf.Clamp01(_config.HudBackgroundAlpha.Value);
                Vector2 size = _style.CalcSize(new GUIContent(_lastMarkup));
                float x = Mathf.Max(0f, _config.HudOffsetX.Value);
                float y = Mathf.Max(0f, Screen.height - _config.HudOffsetY.Value - size.y);
                Rect rect = new Rect(x, y, size.x + 10f, size.y + 6f);

                if (alpha > 0f)
                {
                    DrawBackground(rect, alpha);
                }
                GUI.Label(rect, _lastMarkup, _style);
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log.Debug("状态徽标绘制异常：" + ex.GetType().Name);
                }
            }
        }

        private string BuildMarkup()
        {
            string state;
            string color;

            // 优先级：熔断 > 补丁关 > 未就绪/降级 > 生效
            if (PatchRuntime.IsTripped)
            {
                state = TextInactive;
                color = ColorRed;
            }
            else if (!_config.PatchEnabled.Value)
            {
                state = TextDisabled;
                color = ColorYellow;
            }
            else if (!PatchRuntime.IsInstalled || !PatchRuntime.IsChannelReady)
            {
                state = TextInactive;
                color = ColorRed;
            }
            else if (IsEffective())
            {
                state = TextActive;
                color = ColorGreen;
            }
            else
            {
                state = TextInactive;
                color = ColorRed;
            }

            return ColorPrefix + Prefix + ColorEnd + " " + color + state + ColorEnd;
        }

        /// <summary>主机需有客机握手并收敛才算生效；客机需已握手+收敛。</summary>
        private static bool IsEffective()
        {
            string role = PatchRuntime.RoleName;
            if (role == "Server")
            {
                return PatchRuntime.IsServerEffective;
            }
            if (role == "Client")
            {
                return PatchRuntime.IsClientEffective;
            }
            return false;
        }

        private void EnsureStyle()
        {
            int fontSize = Mathf.Clamp(_config.HudFontSize.Value, 8, 36);
            if (_style != null && _styleFontSize == fontSize)
            {
                return;
            }
            _style = new GUIStyle(GUI.skin.label)
            {
                fontSize = fontSize,
                richText = true
            };
            _styleFontSize = fontSize;
        }

        private static void DrawBackground(Rect rect, float alpha)
        {
            Color prev = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, alpha);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
        }
    }
}
