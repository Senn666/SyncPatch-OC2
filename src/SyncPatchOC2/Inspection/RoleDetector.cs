using System;
using System.Reflection;
using SyncPatchOC2.Logging;
using UnityEngine;

namespace SyncPatchOC2.Inspection
{
    /// <summary>
    /// 只读角色探测。游戏侧 MultiplayerController.IsServer() 为 private（UNKNOWN 公开 API），
    /// 因此这里反射读取私有字段 m_NodeType（枚举 MultiplayerController.NodeType:
    /// Uninitialised=0 / Server=1 / Client=2）。仅诊断用，不改变任何行为。
    /// </summary>
    internal sealed class RoleDetector
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly LogRouter _log;
        private FieldInfo _nodeTypeField;
        private object _controller;
        private float _lastRefresh;
        private string _lastRole = "unknown";

        public bool IsServer { get; private set; }
        public bool IsClient { get; private set; }

        public string LastRole
        {
            get { return _lastRole; }
        }

        public RoleDetector(LogRouter log)
        {
            _log = log;
        }

        public void Refresh()
        {
            try
            {
                _controller = UnityEngine.Object.FindObjectOfType<MultiplayerController>();
                if (_controller == null)
                {
                    SetRole("unknown", false, false);
                    return;
                }

                if (_nodeTypeField == null)
                {
                    _nodeTypeField = typeof(MultiplayerController).GetField("m_NodeType", PrivateInstance);
                    if (_nodeTypeField == null)
                    {
                        _log.Warn("角色探测：找不到私有字段 m_NodeType，保持 unknown（UNKNOWN）");
                        SetRole("unknown", false, false);
                        return;
                    }
                }

                object value = _nodeTypeField.GetValue(_controller);
                string name = value == null ? "unknown" : value.ToString();
                SetRole(name, name == "Server", name == "Client");
            }
            catch (Exception ex)
            {
                _log.Warn("角色探测异常：" + ex.GetType().Name + "，保持 unknown");
                SetRole("unknown", false, false);
            }
        }

        public void RefreshThrottled()
        {
            if (Time.unscaledTime - _lastRefresh < 1f)
            {
                return;
            }
            _lastRefresh = Time.unscaledTime;
            Refresh();
        }

        private void SetRole(string role, bool server, bool client)
        {
            if (role != _lastRole)
            {
                _log.Info("角色变化：" + _lastRole + " -> " + role);
            }
            _lastRole = role;
            IsServer = server;
            IsClient = client;
        }
    }
}
