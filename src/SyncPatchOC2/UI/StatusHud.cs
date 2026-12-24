using System;
using SyncPatchOC2.Config;
using SyncPatchOC2.Logging;
using SyncPatchOC2.Patch;
using UnityEngine;

namespace SyncPatchOC2.UI
{
    /// <summary>
    /// 状态徽标（IMGUI）：左下角小字，SyncPatch 白色前缀 + 状态词分色。
    /// v0.2.0 四态语义：未开启（黄，补丁关）/ 监测中（青蓝，已启用但当前无实际效果）/
    /// 干预中（绿，客机估算原版纠偏被挡 ≥ 效果阈值并保持 2s，或主机收到至少一个客机效果位并保持 2s）。
    /// 开关开但通道未就绪 / 握手未建立 / 熔断：文字保持“监测中”、颜色变红（已退回原版降级）。
    /// 始终显示；AlwaysShow=false 时状态变化后显示数秒再隐藏。
    /// 只读，不改游戏行为；字号/透明度/偏移/显示模式全部配置化。
    /// </summary>
    internal sealed class StatusHud
    {
        private const string Prefix = "SyncPatch";
        private const string TextDisabled = "未开启";
        private const string TextMonitoring = "监测中";
        private const string TextIntervening = "干预中";

        private const string ColorPrefix = "<color=#FFFFFF>";
        private const string ColorYellow = "<color=#FFD54A>";
        private const string ColorCyan = "<color=#4FC3F7>";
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
            // 总开关优先：关闭=未开启（黄），不看其他状态
            if (!_config.PatchEnabled.Value)
            {
                return ColorPrefix + Prefix + ColorEnd + " " + ColorYellow + TextDisabled + ColorEnd;
            }

            bool degraded = PatchRuntime.IsTripped || !PatchRuntime.IsInstalled || !PatchRuntime.IsChannelReady;
            bool intervening = false;
            string role = PatchRuntime.RoleName;
            if (!degraded)
            {
                if (role == "Server")
                {
                    // v0.2.0：主机仅在收到客机“干预中”效果位（并保持 2s）时显示干预中
                    intervening = PatchRuntime.IsServerEffectActive;
                }
                else if (role == "Client")
                {
                    if (!PatchRuntime.IsClientLinked)
                    {
                        // 握手/心跳未建立：已启用但未接通主机 → 文字仍为监测中、变红
                        degraded = true;
                    }
                    else
                    {
                        // v0.2.0：客机按实际效果（估算原版纠偏被挡 ≥ 阈值并保持）显示，不看干预期状态位
                        intervening = PatchRuntime.IsClientEffectActive;
                    }
                }
                else
                {
                    degraded = true;
                }
            }

            if (degraded)
            {
                return ColorPrefix + Prefix + ColorEnd + " " + ColorRed + TextMonitoring + ColorEnd;
            }
            if (intervening)
            {
                return ColorPrefix + Prefix + ColorEnd + " " + ColorGreen + TextIntervening + ColorEnd;
            }
            return ColorPrefix + Prefix + ColorEnd + " " + ColorCyan + TextMonitoring + ColorEnd;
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
