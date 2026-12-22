using System;
using HarmonyLib;
using Jotunn.Entities;

namespace ValheimFurryProject;

[HarmonyPatch(typeof(ZNet), nameof(ZNet.RPC_PeerInfo))]
internal sealed class SpeciesMenuCommand : ConsoleCommand
{
    private const string RequestRpc = FurheimIds.Guid + ".RequestSpeciesMenu";
    private const string OpenRpc = FurheimIds.Guid + ".OpenSpeciesMenu";

    public override string Name => "furheim_species";
    public override string Help => Loc.T("furheim_cmd_help");

    public override void Run(string[] args, Terminal context)
    {
        var net = ZNet.instance;
        string target = string.Join(" ", args).Trim();
        if (target.Length >= 2 && target[0] == '"' && target[target.Length - 1] == '"')
            target = target.Substring(1, target.Length - 2);

        if (net == null || Game.instance == null)
            context.AddString(Loc.T("furheim_cmd_unavailable"));
        else if (net.IsServer())
            context.AddString(Loc.T(Deliver(net, null, target)));
        else if (net.GetServerRPC() is { } server && server.IsConnected())
            server.Invoke(RequestRpc, target);
        else
            context.AddString(Loc.T("furheim_cmd_unavailable"));
    }

    [HarmonyPostfix]
    internal static void Register(ZNet __instance, ZRpc rpc)
    {
        var peer = __instance.GetPeer(rpc);
        if (peer == null || !peer.IsReady()) return;
        // Прямой RPC привязан к соединению. Клиент передаёт только имя получателя.
        if (__instance.IsServer()) rpc.Register<string>(RequestRpc, Request);
        else if (peer.m_server) rpc.Register(OpenRpc, Receive);
    }

    private static void Request(ZRpc rpc, string target)
    {
        var net = ZNet.instance;
        if (net == null || !net.IsServer()) return;
        var caller = net.GetPeer(rpc);
        if (caller == null || !caller.IsReady() || !net.IsAdmin(caller.m_socket.GetHostName()))
        {
            net.RemotePrint(rpc, Loc.T("furheim_cmd_denied"));
            return;
        }
        net.RemotePrint(rpc, Loc.T(Deliver(net, caller, target)));
    }

    private static string Deliver(ZNet net, ZNetPeer? caller, string target)
    {
        ZNetPeer? recipient = caller;
        if (target.Length != 0)
        {
            bool host = Player.m_localPlayer != null &&
                string.Equals(Player.m_localPlayer.GetPlayerName(), target, StringComparison.OrdinalIgnoreCase);
            recipient = null;
            foreach (var peer in net.GetPeers())
            {
                if (!peer.IsReady() || !string.Equals(peer.m_playerName, target, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (host || recipient != null) return "furheim_cmd_ambiguous";
                recipient = peer;
            }
            if (!host && recipient == null) return "furheim_cmd_missing";
        }

        if (recipient == null)
            return SpeciesMenu.OpenForAdmin() ? "furheim_cmd_opened" : "furheim_cmd_unavailable";
        if (!recipient.m_rpc.IsConnected()) return "furheim_cmd_missing";
        recipient.m_rpc.Invoke(OpenRpc);
        return "furheim_cmd_sent";
    }

    private static void Receive(ZRpc rpc)
    {
        var net = ZNet.instance;
        if (net == null || net.IsServer() || !ReferenceEquals(net.GetServerRPC(), rpc)) return;
        if (!SpeciesMenu.OpenForAdmin()) Plugin.Log.LogWarning(Loc.T("furheim_cmd_unavailable"));
    }
}
