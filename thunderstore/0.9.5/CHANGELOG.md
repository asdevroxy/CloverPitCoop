# Changelog

## 0.9.5
- Unholy Fusion DLC: each player gets it if they own it. A player without the DLC can't join a host whose run uses a DLC memory card, and both players are told why.
- Fusion charms your partner has show as a spinning question mark if you don't have the DLC.
- New host rule `rules.forceDisableDlc`, also in the F6 menu, turns the DLC off for everyone (from the next run).

## 0.9.4
- Direct IP games can be protected with a password (`connection.directPassword`, same on both sides).
- Networking hardening: nothing is accepted from a partner before the handshake, limits on message size and on how much can queue up, rate limits on resend requests, and partner names and texts are cleaned.

## 0.9.3
- First Thunderstore release.
