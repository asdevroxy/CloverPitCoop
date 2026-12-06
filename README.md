# CloverPit Co-op

A BepInEx 5 mod that turns CloverPit into a 2-player online co-op game (Steam lobby or direct IP).

- Widened room: two slot machines and desks side by side, shared ATM in the middle.
- Shared coins, clover tickets, deposit and interest; debt and deadline bonus x2; win or lose together.
- Separate charms, shop and phone; same memory card (host's); shared skeleton; per-player keys, both needed for the door.
- The partner's half of the room mirrors their real station live (charms, screen, texts, animations).

## Build
`dotnet build src/CloverPitCoop/CloverPitCoop.csproj -c Release -p:GameDir="<CloverPit folder>"`
(references the game's Managed DLLs and BepInEx). Drop `CloverPitCoop.dll` into `BepInEx/plugins`. Both players need the same build.

In game: press F6 for the co-op menu.

## Settings

Every setting lives in `BepInEx/config/CloverPitCoop.json`. It is created on first launch with every key and its default.
Save the file while the game runs to apply it (room layout re-applies live). Delete a key to get its default back.

Sections: `general`, `rules` (multipliers and every co-op rule switch), `sync` (rates, screen stream, sounds, colours,
lights, particles, timeouts), `avatar`, `ui`, `connection`, `layout` (shared object placements), `debug`.

When you join someone, their `rules` and `layout` are used for that session only. Your own file is never changed,
and your values come back when you disconnect. Everything else (sync rates, sounds, UI, keys) stays yours.

Both players need the same mod version (`sync.requireSameModVersion`).

`general.rebuildGameMeshes` (default on) lets the mod rebuild two game meshes at runtime: it cuts the floor junction
box out of the grate and splits the wall decorations so the partner side gets them without mirrored graffiti. Turn it
off if another mod touches those meshes or something looks wrong. It applies from the next run.

## DLC (Unholy Fusion)

Each player gets the DLC (surgery machine, fusion charms, DLC memory cards) only if they own it.
`rules.forceDisableDlc` turns it off for everyone; like every rule, the host's value is used by both players while
linked, without changing the joiner's file. It applies from the next run. Since the joiner plays the host's memory card, a player without the DLC can't join
a host whose run uses a DLC memory card: both players are told why. If the host picks a DLC card while linked with
such a player, that player is disconnected the same way. A player without the DLC sees a spinning purple question mark in place
of each Fusion charm the partner has.

## Direct (IP) games

Both players type the same password in the **Password** row of the F6 menu (or set `connection.directPassword` in
their config file) before hosting or joining a direct game. It's each player's own setting: the host's settings
never change it, and the menu shows it masked.
The password is checked with a challenge-response, so it is never sent over the network, but the game traffic
itself is not encrypted. With no password, anyone who can reach the host's port can join, so only leave it empty on
a LAN you trust. Steam games don't use it.

## Players menu

F6 → Players: see who you're linked with (Steam id or IP), kick them, ban them for this session or permanently,
and clear bans. Kicks and bans need a second click to confirm. Permanent bans live in
`BepInEx/config/CloverPitCoop.bans.txt` (one id per line; delete a line to unban). Steam lobbies can't kick, so
after a kick/ban (or a banned player trying to join) the host opens a fresh lobby: invite your friend again.
As the joiner, "Leave the game" disconnects, and bans stop you from joining that host again.
