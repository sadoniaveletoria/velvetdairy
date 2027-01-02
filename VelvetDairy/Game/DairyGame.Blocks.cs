using System;
using System.Collections.Generic;
using System.Linq;
using VelvetDairy.Network;

namespace VelvetDairy.Game;

/// <summary>
/// Players you've blocked: they can't milk you, breed you, care for you, feed you or invite you. Your plugin ignores
/// them, and the server refuses their grooming, feeding, musk and invites (it goes by character, not by name).
/// </summary>
public sealed partial class DairyGame
{
    private List<Farmhand> BlockList => F.BlockedPlayers ??= new List<Farmhand>();
    private bool blocksSent;

    /// <summary>You've blocked this character (world by id, or by name when that's all there is).</summary>
    public bool IsBlocked(string name, uint worldId = 0, string worldName = "") =>
        name.Length > 0 && BlockList.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            (worldId != 0 ? b.WorldId == worldId : worldName.Length == 0 || b.WorldName.Equals(worldName, StringComparison.OrdinalIgnoreCase)));

    public IReadOnlyList<Farmhand> BlockedPlayers => BlockList;

    public void Block(string name, uint worldId, string worldName)
    {
        if (name.Length == 0 || worldId == 0 || IsBlocked(name, worldId)) return;
        BlockList.Add(new Farmhand { Name = name, WorldId = worldId, WorldName = worldName });
        if (MilkAsk is { } a && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) MilkAsk = null;
        if (BreedAsk is { } b && b.Equals(name, StringComparison.OrdinalIgnoreCase)) BreedAsk = null;
        // Anything they were doing to you stops
        if (Active is { Kind: SessionKind.Hand } s && s.Hand?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true) Stop($"You blocked {name}.");
        plugin.SaveConfig();
        SendBlocks();
        Say($"You blocked {name}. They can't milk, breed, care for or invite you (undo in Settings > Blocked players).", 1);
    }

    public void Unblock(string name, uint worldId)
    {
        if (BlockList.RemoveAll(b => b.WorldId == worldId && b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0) return;
        plugin.SaveConfig();
        SendBlocks();
        Say($"You unblocked {name}.", 0);
    }

    /// <summary>Blocks your current scene partner (the breeding pop-up's Block).</summary>
    public void BlockScenePartner()
    {
        var name = SceneNow.PartnerName;
        var pc = Plugin.ObjectTable.OfType<Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter>()
            .FirstOrDefault(p => p.Name.TextValue.Equals(name, StringComparison.OrdinalIgnoreCase));
        BreedAsk = null;
        if (pc == null)
        {
            Say($"{name} isn't nearby, so they can't be blocked from here. Right-click them > Eorzea Milkers > Block.", 2);
            return;
        }

        Block(pc.Name.TextValue, pc.HomeWorld.RowId, pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
    }

    /// <summary>This name is a bull of your dairy (for the breeding pop-up's wording).</summary>
    public bool IsDairyBull(string name) => DairyMember(name, "") is { } m && m.Has("bull");

    /// <summary>Sends the list to the server (after a change, and once a session).</summary>
    private void SendBlocks()
    {
        if (!Networked) return;
        blocksSent = true;
        Net.PutBlocks(BlockList.Select(b => NetClient.CharHash(b.Name, b.WorldId)), e => Diag.Warn("net", $"Couldn't send the block list: {e}"));
    }

    /// <summary>Once a session, when the network is up: the server's list matches this save's.</summary>
    public void SyncBlocksOnce()
    {
        // (nothing to send while the list is empty: the server starts with none)
        if (!blocksSent && BlockList.Count > 0 && Networked && Net.Last != null) SendBlocks();
    }
}
