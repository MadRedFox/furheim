using BepInEx.Configuration;
using Jotunn.Managers;
using ValheimFurryProject;

internal static class SpeciesMenuChecks
{
    internal static void Run(Action<bool, string> check, ConfigFile config)
    {
        var world = ZNet.instance;
        var original = Player.m_localPlayer;
        var host = Player.m_localPlayer = new Player { Name = "Host" };
        var rule = config.Entries["Server/AllowSpeciesChanges"];
        var features = config.Entries["Server/EnableRacialFeatures"];
        var command = new SpeciesMenuCommand();
        var terminal = new Terminal();
        check(command.Name == "furheim_species", "Unexpected species command.");
        SpeciesMenu.Shortcut();
        check(SpeciesMenu.Visible && !SpeciesMenu.HasAdminGrant(host), "Shortcut did not open the editor directly.");
        SpeciesMenu.Next();
        string draft = SpeciesMenu.DraftCode;
        int refreshes = SpeciesMenu.Refreshes;
        SpeciesConfig.SetArmorHidden(host.Name, true);
        check(SpeciesMenu.Refreshes == refreshes + 1 && SpeciesMenu.DraftCode == draft &&
            !CharacterRace.TryGet(host, out _), "Changing armor disturbed the appearance draft.");
        SpeciesMenu.Save();
        check(SpeciesMenu.Visible && CharacterRace.GetEffective(host) == draft, "Normal save closed the editor.");
        SpeciesMenu.Shortcut();
        check(!SpeciesMenu.Visible && GUIManager.Blocks == 0, "Shortcut left a panel or input block behind.");

        SpeciesMenu.Shortcut();
        SpeciesMenu.EditBody(new(108, 100));
        host.Controller.UpdateStates();
        check(host.Controller.Proportions.Matches(new(108, 100)) && !host.m_customData.ContainsKey(BodyProportions.Key)
            && host.View.Data.GetString(BodyProportions.Key, "") == "", "Body preview escaped the editor.");
        SpeciesMenu.Shortcut();
        host.Controller.UpdateStates();
        check(host.Controller.Proportions.Matches(default), "Closing the editor kept a body preview.");

        SpeciesMenu.Shortcut();
        SpeciesMenu.EditBody(new(115, 100));
        Game.instance.Mismatch = true;
        SpeciesMenu.Save();
        Game.instance.Mismatch = false;
        check(!host.m_customData.ContainsKey(BodyProportions.Key) &&
            host.View.Data.GetString(BodyProportions.Key, "") == "", "Failed save published body changes.");
        SpeciesMenu.Save();
        check(host.m_customData[BodyProportions.Key] == "115,100" &&
            host.View.Data.GetString(BodyProportions.Key, "") == "115,100" && host.PublishedChanges == 0,
            "Body-only save failed or edited the player's hair or model.");
        SpeciesMenu.Shortcut();
        var remote = new Player();
        remote.View.Owner = false;
        remote.View.Data.Set(BodyProportions.Key, "115,100");
        remote.Controller.UpdateStates();
        check(remote.Controller.Proportions.Matches(new(115, 100)) && remote.View.Data.Writes == 1,
            "Remote body settings were lost or rewritten.");
        check(!SpeciesEquip.Set(host, draft, proportions: new(116, 0)) &&
            !SpeciesEquip.Set(host, RaceIdentity.Human, proportions: new(100, 10)),
            "Invalid body settings were accepted.");
        SpeciesMenu.Shortcut();
        SpeciesMenu.EditBody(default);
        SpeciesMenu.Save();
        SpeciesMenu.Shortcut();
        check(!host.m_customData.ContainsKey(BodyProportions.Key) &&
            host.View.Data.GetString(BodyProportions.Key, "missing") == "", "Reset left stale proportions.");

        SpeciesMenu.Shortcut();
        SpeciesMenu.Next();
        rule.Value = false;
        SpeciesMenu.Save();
        features.Value = true;
        SpeciesMenu.Shortcut();
        check(SpeciesConfig.EnableRacialFeatures && !SpeciesMenu.Visible && GUIManager.Blocks == 0 &&
            CharacterRace.GetEffective(host) == draft, "Server lock or feature stub changed access or saved a draft.");
        features.Value = false;
        command.Run([], terminal);
        check(SpeciesMenu.Visible && SpeciesMenu.HasAdminGrant(host), "Host could not open a locked editor.");
        SpeciesMenu.Next();
        string selected = SpeciesMenu.DraftCode;
        command.Run([], terminal);
        check(SpeciesMenu.Visible && selected == SpeciesMenu.DraftCode, "Duplicate grant reset the editor.");
        Game.instance.Fail = true;
        SpeciesMenu.Save();
        Game.instance.Fail = false;
        check(SpeciesMenu.Visible && SpeciesMenu.HasAdminGrant(host) && CharacterRace.GetEffective(host) == draft,
            "Failed save consumed the grant or changed the player.");
        SpeciesMenu.Save();
        check(!SpeciesMenu.Visible && GUIManager.Blocks == 0 && CharacterRace.GetEffective(host) == selected &&
            !SpeciesEquip.Set(host, draft) && !rule.Value, "One admin save unlocked subsequent changes.");

        var server = ZNet.instance = new ZNet();
        var admin = server.Connect("admin-id", "Jarl");
        var guest = server.Connect("guest-id", "Silver Fox");
        var client = new ZNet { Server = false };
        var connection = client.Connect("server", "World");
        void Request(ZNetPeer sender, params string[] args)
        {
            ZNet.instance = client;
            command.Run(args, terminal);
            ZNet.instance = server;
            connection.m_rpc.DeliverTo(sender.m_rpc);
        }

        server.Admins.Add("admin-id");
        Request(guest);
        Request(guest, "Jarl");
        check(guest.m_rpc.Reply == "furheim_cmd_denied" && guest.m_rpc.Pending + admin.m_rpc.Pending == 0 &&
            !SpeciesMenu.Visible, "Non-admin could open an editor.");
        Request(admin, "HOsT");
        check(SpeciesMenu.Visible && SpeciesMenu.HasAdminGrant(host), "Remote admin could not target the host.");
        SpeciesMenu.Close();
        Request(admin, "Silver");
        check(admin.m_rpc.Reply == "furheim_cmd_missing" && guest.m_rpc.Pending == 0, "Accepted a partial player name.");
        var duplicate = server.Connect("another-id", "SILVER FOX");
        Request(admin, "Silver", "Fox");
        check(admin.m_rpc.Reply == "furheim_cmd_ambiguous" && guest.m_rpc.Pending + duplicate.m_rpc.Pending == 0,
            "Dispatched a grant to an ambiguous name.");
        duplicate.Ready = false;
        Request(admin, "\"silver", "fox\"");
        check(guest.m_rpc.Pending == 1 && admin.m_rpc.Pending == 0 && !SpeciesMenu.Visible,
            "Quoted name did not select the remote player.");
        Request(admin);
        check(admin.m_rpc.Pending == 1, "Remote admin could not target themselves.");
        server.Admins.Clear();
        Request(admin);
        check(admin.m_rpc.Pending == 1 && admin.m_rpc.Reply == "furheim_cmd_denied", "Admin status was cached.");

        var target = Player.m_localPlayer = new Player { Name = "Silver Fox" };
        ZNet.instance = client;
        guest.m_rpc.DeliverTo(connection.m_rpc);
        check(SpeciesMenu.Visible && SpeciesMenu.HasAdminGrant(target) && !DevNoon.Available,
            "Server grant did not open the remote editor or exposed host time control.");
        SpeciesMenu.Next();
        SpeciesMenu.Save();
        SpeciesMenu.Shortcut();
        check(CharacterRace.TryGet(target, out _) && !SpeciesMenu.Visible && !SpeciesMenu.HasAdminGrant(target),
            "Remote grant failed to save or allowed reopening.");
        ZNet.instance = server;
        Player.m_localPlayer = null;
        command.Run(["Silver", "Fox"], terminal);
        check(guest.m_rpc.Pending == 1 && terminal.Last == "furheim_cmd_sent",
            "Dedicated server needed a local character to dispatch a grant.");
        ZNet.instance = client;
        Player.m_localPlayer = target;
        guest.m_rpc.DeliverTo(connection.m_rpc);
        SpeciesMenu.Shortcut();
        check(!SpeciesMenu.HasAdminGrant(target) && !SpeciesEquip.Set(target, draft), "Close retained a grant.");

        var jarl = Player.m_localPlayer = new Player { Name = "Jarl" };
        admin.m_rpc.DeliverTo(connection.m_rpc);
        check(SpeciesMenu.HasAdminGrant(jarl), "Admin's self-grant did not reach the active character.");
        Player.m_localPlayer = new Player { Name = jarl.Name };
        check(!SpeciesMenu.HasAdminGrant(jarl) && !SpeciesMenu.HasAdminGrant(Player.m_localPlayer),
            "Grant survived character replacement.");
        SpeciesMenu.RefreshIfOpen();
        check(!SpeciesMenu.Visible && GUIManager.Blocks == 0, "Character replacement left input blocked.");
        ZNet.instance = server;
        Player.m_localPlayer = host;
        command.Run(["Silver", "Fox"], terminal);
        command.Run(["Silver", "Fox"], terminal);
        ZNet.instance = client;
        Player.m_localPlayer = target;
        guest.m_rpc.DeliverTo(connection.m_rpc);
        check(SpeciesMenu.HasAdminGrant(target), "Could not open the editor before disconnect.");
        client.GetPeers().Remove(connection);
        client.Connect("new-server", "World");
        SpeciesMenu.RefreshIfOpen();
        check(!SpeciesMenu.Visible && GUIManager.Blocks == 0 && !SpeciesMenu.HasAdminGrant(target),
            "Grant survived a new server connection.");
        guest.m_rpc.DeliverTo(connection.m_rpc);
        check(!SpeciesMenu.Visible, "A stale server connection opened the editor.");
        ZNet.instance = world;
        if (SpeciesConfig.EnableDevMenu)
        {
            PlayerCustomizaton.Barber = true;
            command.Run([], terminal);
            PlayerCustomizaton.Barber = false;
            check(!SpeciesMenu.Visible && terminal.Last == "furheim_cmd_unavailable", "Grant bypassed barber guard.");
        }
        Player.m_localPlayer = original;
        rule.Value = true;
    }
}
