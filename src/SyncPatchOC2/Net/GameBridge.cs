using System;
using System.Reflection;
using Team17.Online;
using Team17.Online.Multiplayer;
using Team17.Online.Multiplayer.Messaging;
using UnityEngine;

namespace SyncPatchOC2.Net
{
    /// <summary>
    /// 对游戏内部对象的反射封装。所有反射点集中于此，失败即降级（返回 false / null），不抛到游戏。
    /// 签名依据 local/reverse-notes.md（阶段 0/1 静态检视），不编造。
    /// </summary>
    internal sealed class GameBridge
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags PublicStatic = BindingFlags.Static | BindingFlags.Public;

        private readonly Logging.LogRouter _log;

        private MultiplayerController _controller;
        private FieldInfo _clientField;
        private FieldInfo _serverField;

        private object _mailboxClient;
        private object _mailboxServer;
        private MethodInfo _clientRegister;
        private MethodInfo _serverRegister;
        private MethodInfo _clientUnregister;
        private MethodInfo _serverUnregister;

        private bool _available;

        public bool Available { get { return _available; } }

        public GameBridge(Logging.LogRouter log)
        {
            _log = log;
        }

        /// <summary>在主控 Awake postfix 后调用：定位单例与私有字段。</summary>
        public bool Initialise()
        {
            try
            {
                _controller = UnityEngine.Object.FindObjectOfType<MultiplayerController>();
                if (_controller == null)
                {
                    _log.Warn("GameBridge：找不到 MultiplayerController，通道不可用");
                    return _available = false;
                }

                Type ctrlType = typeof(MultiplayerController);
                _clientField = ctrlType.GetField("m_LocalClient", PrivateInstance);
                _serverField = ctrlType.GetField("m_LocalServer", PrivateInstance);
                if (_clientField == null || _serverField == null)
                {
                    _log.Warn("GameBridge：m_LocalClient / m_LocalServer 反射失败，通道不可用");
                    return _available = false;
                }

                Type mailboxType = Type.GetType("Mailbox, Assembly-CSharp");
                if (mailboxType == null)
                {
                    _log.Warn("GameBridge：Mailbox 类型解析失败，通道不可用");
                    return _available = false;
                }
                _mailboxClient = mailboxType.GetField("Client", PublicStatic).GetValue(null);
                _mailboxServer = mailboxType.GetField("Server", PublicStatic).GetValue(null);

                Type callbackType = typeof(OrderedMessageReceivedCallback);
                _clientRegister = mailboxType.GetMethod("RegisterForMessageType", new[] { typeof(MessageType), callbackType });
                _clientUnregister = mailboxType.GetMethod("UnregisterForMessageType", new[] { typeof(MessageType), callbackType });
                _serverRegister = _clientRegister;
                _serverUnregister = _clientUnregister;
                if (_mailboxClient == null || _mailboxServer == null || _clientRegister == null)
                {
                    _log.Warn("GameBridge：Mailbox 回调方法反射失败，通道不可用");
                    return _available = false;
                }

                _available = true;
                return true;
            }
            catch (Exception ex)
            {
                _log.Warn("GameBridge 初始化异常：" + ex.GetType().Name + " " + ex.Message);
                return _available = false;
            }
        }

        public Client GetClient()
        {
            return _available ? _clientField.GetValue(_controller) as Client : null;
        }

        public Server GetServer()
        {
            return _available ? _serverField.GetValue(_controller) as Server : null;
        }

        public void RegisterExampleCallback(bool onServer, OrderedMessageReceivedCallback callback)
        {
            if (!_available)
            {
                return;
            }
            object mailbox = onServer ? _mailboxServer : _mailboxClient;
            MethodInfo method = onServer ? _serverRegister : _clientRegister;
            method.Invoke(mailbox, new object[] { MessageType.Example, callback });
        }

        public void UnregisterExampleCallback(bool onServer, OrderedMessageReceivedCallback callback)
        {
            if (!_available)
            {
                return;
            }
            object mailbox = onServer ? _mailboxServer : _mailboxClient;
            MethodInfo method = onServer ? _serverUnregister : _clientUnregister;
            method.Invoke(mailbox, new object[] { MessageType.Example, callback });
        }

        /// <summary>按实体 ID 取 chef GameObject（EntitySerialisationEntry.m_GameObject 为 public）。</summary>
        public GameObject GetChefObject(uint entityId)
        {
            try
            {
                EntitySerialisationEntry entry = EntitySerialisationRegistry.GetEntry(entityId);
                return entry == null ? null : entry.m_GameObject;
            }
            catch (Exception ex)
            {
                _log.Debug("GetChefObject 异常：" + ex.GetType().Name);
                return null;
            }
        }
    }
}
