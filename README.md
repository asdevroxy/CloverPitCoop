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
