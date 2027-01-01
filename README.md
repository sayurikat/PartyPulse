# Party Pulse

Party Pulse is a Dalamud plugin foundation for FFXIV venue visitors, staff, and managers.

The current milestone provides:

- public venue discovery by `PULSE-XXXXXX` code;
- public venue discovery from the player's current world, housing district, ward, and plot;
- `/pulse addvenue PULSE-XXXXXX`;
- locally saved multi-venue profiles and venue selection;
- public venue name/address display for visitors without an account;
- optional staff registration on the same saved venue using an invite code;
- account recovery that revokes all other devices for that venue user;
- refresh-token authentication and explicit rotation confirmation;
- access tokens kept in memory only;
- per-device refresh tokens persisted through Dalamud configuration;
- permission-gated venue-user listing and management;
- one-time invite and recovery-code issuance, with codes shown in the UI and local chat;
- profile editing for display names and Discord handles;
- dynamic granular-permission checkboxes backed by the server permission catalog;
- target-assisted user creation;
- Discord giveaway creation, copy/edit workflows, channel selection, and opening-based giveaway schedulers;
- Discord venue-status configuration with opening/closed templates, postable-channel selection, and current publication diagnostics;
- placeholder tabs for VIP, staff, payout, bar, games, and greeter modules.

## Visitor flow

A visitor can add a venue without authentication:

```text
/pulse addvenue PULSE-XXXXXX
```

The settings window also accepts the public code and, while the player is standing on a residential plot, offers an address-based add button. The API returns public venue details only: internal ID, public code, name, and address.

## Staff flow

A saved visitor venue can be upgraded in place. Enter the owner-issued invite code under that venue in Settings. The plugin sends the venue's public code, current character/home world, device name, and invite code. It immediately persists the returned device ID and refresh token before confirming authentication.

Normal startup authentication uses the public venue code and the stored per-device refresh token. If confirmation is lost, the pending token remains recoverable on the next refresh.


## Venue-user management

Authenticated users with `venue.users.view` receive a User List tab. Additional actions are independently controlled by `venue.users.create`, `venue.users.edit`, `venue.users.recover`, and `venue.users.permissions.manage`. The special `venue.owner` permission remains outside the normal checklist and satisfies every venue permission check.

Creating a user returns a one-time invite code. Creating a recovery code invalidates older unused recovery codes; existing devices are revoked only when the recovery code is redeemed. Raw codes are kept only in memory by the plugin and are also printed to local PartyPulse chat output for copying.

## Development

Open `PartyPulse.sln` and build the `PartyPulse` project. The Dalamud SDK packages the output as `latest.zip`.

- `/pulse` opens the main window.
- `/pulse config` opens settings.
- `/pulse addvenue PULSE-XXXXXX` adds a public venue.

### Runtime diagnostics

Load a Debug build of PartyPulse as a Dalamud Dev Plugin and run `/pulse diagnostics` in game to inspect Shoutrunner, Party Finder automation, Dropbox, and Lifestream. **Refresh** reads the current state and **Copy JSON** copies the snapshot for local debugging.

For shared game state, load the standalone FFXIV Runtime Bridge in the same Dalamud profile. Run `scripts/Get-FfxivRuntimeStatus.ps1` from the bridge checkout, adding `-IncludeGameState` for the game snapshot.

Do not commit live refresh tokens or plugin configuration files.
