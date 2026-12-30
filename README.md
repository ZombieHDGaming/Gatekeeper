# Gatekeeper

Desk tool for start.gg tournaments: imports every participant with their events and what they owe, lets staff
record payments and check-ins, and re-syncs from start.gg every 30 seconds without touching local changes.

A native desktop app (Avalonia, .NET 10) that also serves the same UI to browsers on the network at
`http://<this-machine>:5080`.

## Run

```sh
dotnet run --project src/Gatekeeper              # desktop window + web UI
dotnet run --project src/Gatekeeper -- --headless  # web UI only
dotnet test
```

The first launch asks for an admin name and password. Then, under **Settings**:

1. Paste credentials and **Save**:
   - **Developer API token** (start.gg > Developer Settings): names, events and check-in from the public API.
   - **Admin Cookie header**: balances and per-event paid flags only exist on start.gg's internal site API and are
     admin-only. While logged in to start.gg as a tournament admin, open the browser dev tools, pick any request to
     `www.start.gg` on the Network tab and copy the value of its `Cookie` request header. It expires; the status line
     says when balances stop coming through.

   Either can be left empty. With neither, players, events and entry fees still import, but amounts owed don't.
2. Paste a tournament link, slug or short link (`start.gg/xyz`) and **Import**. One tournament is tracked at a time;
   importing another first copies the database to `gatekeeper.<slug>-<timestamp>.db`.

Admins can also add staff accounts there. Staff can record payments, check-ins and notes; only admins import,
void payments, and manage users and credentials.

## Local changes win

start.gg's balance and check-in are stored separately from local values, and a sync only writes the former.

- Recording a payment, or overriding the amount owed or check-in, sets a local value (✎) that is shown from then on.
- If start.gg later changes that value, the row is flagged (⚠) with what start.gg now says; choose to keep the local
  value or discard it.
- Once start.gg agrees with a local value, the local value is dropped and the player follows start.gg again.
- Payments are a ledger (amount, method, note, who, when) and are never changed by a sync.

Nothing is written back to start.gg.

## Notes

- Data is in the user's local app data folder under `Gatekeeper/` (`GATEKEEPER_DATA` overrides it);
  `GATEKEEPER_URL` overrides the listen address. The start.gg token and cookie are stored there unencrypted.
- The web UI is plain HTTP, meant for a trusted local network.
- The database is created on first run without migrations: after changing `Data.cs`, delete it or add migrations.
