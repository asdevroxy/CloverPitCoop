using BepInEx.Configuration;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>Position + turn for one shared object that moves away from the vanilla right wall.</summary>
    internal class PlacementConfig
    {
        public readonly ConfigEntry<Vector3> Position;
        public readonly ConfigEntry<float> Yaw;

        public PlacementConfig(ConfigFile cfg, string key, Vector3 pos, float yaw, string what)
        {
            Position = cfg.Bind("Layout", key + "Position", pos, $"World position of the {what} (its pivot). The seam between the two halves is x = 4; back wall z = 7, front wall z = -7.");
            Yaw = cfg.Bind("Layout", key + "Yaw", yaw, $"Degrees the {what} is turned around Y from its vanilla spot on the right wall. -90 faces into the room from the back wall, 90 from the front wall.");
        }
    }

    internal class CoopConfig
    {
        public readonly ConfigEntry<bool> Enabled;
        public readonly ConfigEntry<int> StartingResourcesMultiplier;
        public readonly PlacementConfig Atm, DeadlineMonitor, PatternsPoster, RewardBox, TicketMachine, DeadlineBonusScreen;
        public readonly ConfigEntry<int> DebtMultiplier, DeadlineBonusMultiplier;
        public readonly ConfigEntry<KeyCode> MenuKey;
        public readonly ConfigEntry<string> DirectJoinAddress;
        public readonly ConfigEntry<int> DirectPort;
        public readonly ConfigEntry<bool> DumpOnLoad;
        public readonly ConfigEntry<KeyCode> DumpKey;
        public readonly ConfigEntry<KeyCode> ReapplyKey;

        public CoopConfig(ConfigFile cfg)
        {
            Enabled = cfg.Bind("General", "Enabled", true, "Turn the co-op mod on or off.");
            StartingResourcesMultiplier = cfg.Bind("Rules", "StartingResourcesMultiplier", 2, "Starting coins and clover tickets of a new run are multiplied by this (shared pool for two players).");

            DeadlineBonusMultiplier = cfg.Bind("Rules", "DeadlineBonusMultiplier", 2, "The deadline bonus (coins and clover tickets for rounds left) is multiplied by this.");
            DebtMultiplier = cfg.Bind("Rules", "DebtMultiplier", 2, "Every deadline's debt is multiplied by this (two players work toward one target).");
            MenuKey = cfg.Bind("Connection", "MenuKey", KeyCode.F6, "Opens the co-op menu (host / invite / join). Navigate with the arrow keys and Enter.");
            DirectJoinAddress = cfg.Bind("Connection", "DirectJoinAddress", "127.0.0.1", "IP address of the host, for direct games (LAN, or the host's public IP with the port forwarded).");
            DirectPort = cfg.Bind("Connection", "DirectPort", 27777, "TCP port for direct games.");

            // Back wall, middle: ATM, deadline monitor above it, patterns poster above that.
            DeadlineMonitor = new PlacementConfig(cfg, "DeadlineMonitor", new Vector3(4.1f, 7.39f, 6.95f), -90f, "deadline monitor");
            Atm = new PlacementConfig(cfg, "Atm", new Vector3(4f, 4f, 6.7f), -90f, "shared ATM");
            // Per player: patterns poster on your side wall above the symbols poster (moved from above the ATM).
            PatternsPoster = new PlacementConfig(cfg, "PatternsPoster", new Vector3(-3.98f, 10.2f, 4.25f), 180f, "your patterns poster");
            // Front wall, middle (shared): clover ticket machine, deadline bonus screen beside it.
            TicketMachine = new PlacementConfig(cfg, "TicketMachine", new Vector3(4.6f, 4.48f, -6.95f), 90f, "clover ticket machine");
            DeadlineBonusScreen = new PlacementConfig(cfg, "DeadlineBonusScreen", new Vector3(3.2f, 4.9f, -6.9f), 90f, "deadline bonus screen");

            // Layout migrations: saved values from older builds would otherwise keep objects where they were.
            var layoutVersion = cfg.Bind("Layout", "LayoutVersion", 1, "Internal: lets new builds move objects to new default spots. Don't edit.");
            if (layoutVersion.Value < 4)
            {
                PatternsPoster.Position.Value = (Vector3)PatternsPoster.Position.DefaultValue;
                PatternsPoster.Yaw.Value = (float)PatternsPoster.Yaw.DefaultValue;
                DeadlineMonitor.Position.Value = (Vector3)DeadlineMonitor.Position.DefaultValue;
                DeadlineMonitor.Yaw.Value = (float)DeadlineMonitor.Yaw.DefaultValue;
                layoutVersion.Value = 4;
            }
            // Per player: your own reward box (holds your door key), front wall above your WC. The partner's copy mirrors it.
            RewardBox = new PlacementConfig(cfg, "RewardBox", new Vector3(2.6f, 6.6f, -6.95f), 90f, "your reward box (door key)");

            DumpOnLoad = cfg.Bind("Debug", "DumpRoomOnLoad", true, "Write the room's object tree with world positions to the BepInEx log when a run loads.");
            DumpKey = cfg.Bind("Debug", "DumpKey", KeyCode.F8, "Key that writes the room's object tree to the log.");
            ReapplyKey = cfg.Bind("Debug", "ReapplyKey", KeyCode.F7, "Key that re-applies the room layout (also happens when this file is saved).");
        }
    }
}
