using Jotunn.Managers;
using UnityEngine;
using ValheimFurryProject;

namespace Jotunn.Entities
{
    internal abstract class ConsoleCommand
    {
        public abstract string Name { get; }
        public abstract string Help { get; }
        public abstract void Run(string[] args, Terminal context);
    }
}

internal sealed class Terminal
{
    internal string Last = "";
    internal void AddString(string text) => Last = text;
}

internal sealed class ZRpc
{
    private readonly Dictionary<string, Action<ZRpc>> _commands = new();
    private readonly Dictionary<string, Action<ZRpc, string>> _requests = new();
    private readonly Queue<(string Name, string? Target)> _messages = new();
    internal string Reply = "";
    internal bool Connected = true;
    internal bool IsConnected() => Connected;
    internal int Pending => _messages.Count;
    internal void Register(string name, Action<ZRpc> action) => _commands.Add(name, action);
    internal void Register<T>(string name, Action<ZRpc, T> action) =>
        _requests.Add(name, action as Action<ZRpc, string> ?? throw new ArgumentException(name));
    internal void Invoke(string name, string? target = null) => _messages.Enqueue((name, target));
    internal void DeliverTo(ZRpc other)
    {
        var (name, target) = _messages.Dequeue();
        if (target == null) other._commands[name](other);
        else other._requests[name](other, target);
    }
}

internal sealed class PeerSocket(string host)
{
    internal string GetHostName() => host;
}

internal sealed class ZNetPeer(string host, string name, bool server)
{
    internal readonly ZRpc m_rpc = new();
    internal readonly PeerSocket m_socket = new(host);
    internal readonly bool m_server = server;
    internal readonly string m_playerName = name;
    internal bool Ready = true;
    internal bool IsReady() => Ready;
}

public sealed partial class ZNet
{
    private readonly List<ZNetPeer> _peers = new();
    internal readonly HashSet<string> Admins = new();
    internal bool IsAdmin(string host) => Admins.Contains(host);
    internal ZNetPeer? GetPeer(ZRpc rpc) => _peers.SingleOrDefault(p => p.m_rpc == rpc);
    internal List<ZNetPeer> GetPeers() => _peers;
    internal ZRpc? GetServerRPC() => _peers.SingleOrDefault(p => p.m_server)?.m_rpc;
    internal void RemotePrint(ZRpc rpc, string message) => rpc.Reply = message;
    internal void RPC_PeerInfo() { }
    internal ZNetPeer Connect(string host, string name)
    {
        var peer = new ZNetPeer(host, name, !Server);
        _peers.Add(peer);
        SpeciesMenuCommand.Register(this, peer.m_rpc);
        return peer;
    }
}

internal static class PlayerCustomizaton
{
    internal static bool Barber;
    internal static bool IsBarberGuiVisible() => Barber;
}

namespace Jotunn.Managers
{
    internal static class GUIManager
    {
        internal static int Blocks;
        internal static void BlockInput(bool block) => Blocks += block ? 1 : -1;
    }
}

namespace ValheimFurryProject
{
    internal static partial class SpeciesMenu
    {
        private static GameObject? _editor;
        private static readonly AppearanceControls? _appearance = SpeciesConfig.EnableDevMenu ? new() : null;
        private sealed class AppearanceControls
        {
            internal DevAppearance Draft = null!;
            internal void Begin(Player player) => Draft = new DevAppearance(player);
        }

        internal static int Refreshes;
        internal static bool Visible => IsOpen && _editor?.activeSelf == true && GUIManager.Blocks == 1;
        internal static string DraftCode => _draft;
        internal static void EditBody(BodyProportions body) => _bodyDraft = body;
        internal static void Shortcut() => Toggle();
        internal static void Next() => Cycle(1);
        internal static void Save() => Apply();
        private static void BuildEditor() => _editor ??= new GameObject("Editor");
        private static void RefreshOptions() => Refreshes++;
        private static void RefreshEditor(string? status = null) => RefreshOptions();
    }
}
