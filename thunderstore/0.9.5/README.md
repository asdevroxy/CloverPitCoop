# CloverPit Co-op

Play CloverPit with a friend. This mod turns the game into a two-player online co-op run: you share one room, one pile of coins and one debt, and you win or lose together. Connect through a Steam lobby or a direct IP connection. Both players need the mod.

## What it does

**A bigger room**
- The room is widened so both players fit side by side, each with their own slot machine and desk.
- The ATM sits in the middle and both of you use it.
- Your partner's half of the room updates live: their charms, their slot machine screen, texts, animations and sounds.
- Your partner appears as a simple avatar with their name above it.

**What you share**
- Coins, clover tickets, the deposit and its interest.
- The debt, doubled to match two players. The deadline bonus is doubled too.
- The memory card (the host's).
- The skeleton.
- The outcome. If the run ends, it ends for both of you.

**What stays yours**
- Your charms, your shop and your phone.
- Your key. Each player has one, and both keys are needed to open the door.

## Installation

Install with a mod manager (r2modman or the Thunderstore Mod Manager). BepInExPack is installed for you. Both players must run the same version of this mod.

Manual install: install BepInExPack, then put `CloverPitCoop.dll` into `BepInEx/plugins`.

## How to play

- Press **F6** in game to open the co-op menu.
- **Steam:** one player hosts a lobby and invites the other through Steam.
- **Direct IP:** the host listens on port 27777 by default, and the other player joins with the host's IP address. The host may need to forward that port. Set the same `connection.directPassword` in both players' config files: without one, anyone who can reach the port can join. The password is never sent over the network, but direct-connection game traffic isn't encrypted.
- Start a run once you are linked. The host's rules are used for the session.

## DLC (Unholy Fusion)

Each player gets the DLC content (surgery machine, fusion charms, DLC memory cards) only if they own it. Since the joiner plays the host's memory card, a player without the DLC can't join a host whose run uses a DLC memory card, and both players are told why. Fusion charms your partner has show as a spinning question mark if you don't have the DLC.

The host can turn the DLC off for everyone with **F6 > DLC**, or `rules.forceDisableDlc` in the config file. It applies from the next run.

## Players menu

Under F6 > Players you can see who you are linked with, kick them, ban them for the session or permanently, and clear bans. Kicks and bans ask for a second click to confirm. Permanent bans are kept in `BepInEx/config/CloverPitCoop.bans.txt`, one per line; delete a line to unban. Steam lobbies cannot kick players, so after a kick or ban the host opens a fresh lobby and invites their friend again.

## Configuration

Every setting is in `BepInEx/config/CloverPitCoop.json`, created on first launch with every option and its default. Save the file while the game is running to apply changes; the room layout re-applies live. Delete a key to get its default back.

When you join someone, their rules and room layout are used for that session only. Your own file is never changed, and your values come back when you disconnect. Your sync, sound, UI and key settings always stay your own.

**Compatibility option:** by default the mod rebuilds two of the game's meshes at runtime. It removes the floor junction box from the grate, and it splits the wall decorations so the partner's side gets the pipes without mirrored graffiti. If another mod changes those meshes or something looks wrong, set `general.rebuildGameMeshes` to false. This applies from the next run.

## Limitations

- Two players only.
- Mods that change the room, the slot machine or the core game rules are likely to conflict.
- This is an early release. If something breaks, please open an issue on GitHub with `BepInEx/LogOutput.log` from both players if you can.

## Source

https://github.com/asdevroxy/CloverPitCoop

This is a fan-made mod and is not affiliated with or endorsed by the developers of CloverPit.
